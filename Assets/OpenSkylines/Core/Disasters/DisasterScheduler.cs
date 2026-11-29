using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>What a disaster cost, as damage, response and evacuation report it (<see cref="DisasterScheduler.Report"/>). Saved.</summary>
    public struct DisasterToll
    {
        /// <summary>Buildings damaged (still standing) and destroyed.</summary>
        public int Damaged, Destroyed;

        /// <summary>People killed, injured, and moved out of harm's way.</summary>
        public int Deaths, Injured, Evacuated;

        /// <summary>What the damage costs to put right, cents.</summary>
        public long CostCents;

        public void Add(DisasterToll o)
        {
            Damaged += o.Damaged;
            Destroyed += o.Destroyed;
            Deaths += o.Deaths;
            Injured += o.Injured;
            Evacuated += o.Evacuated;
            CostCents += o.CostCents;
        }

        public readonly bool IsZero => Damaged == 0 && Destroyed == 0 && Deaths == 0 && Injured == 0 && Evacuated == 0 && CostCents == 0;
    }

    /// <summary>One disaster, coming, striking, or in its aftermath. Saved by the scheduler.</summary>
    public sealed class Disaster
    {
        /// <summary>Unique in the game, from 1, never reused.</summary>
        public int Id { get; internal set; }

        public string KindId { get; internal set; }

        /// <summary>The kind; null when the save names one the game no longer has (it then just runs out its times).</summary>
        public DisasterKind Kind { get; internal set; }

        /// <summary>0 (barely) to 1 (the worst the kind does).</summary>
        public double Severity { get; internal set; }

        public DisasterPlace Place;

        public DisasterOrigin Origin { get; internal set; }

        /// <summary>The disaster that brought this one on (<see cref="DisasterOrigin.Chained"/>), or 0.</summary>
        public int CauseId { get; internal set; }

        public DisasterPhase Phase { get; internal set; }

        /// <summary>Calendar ms it was made, it strikes (end of the warning), its aftermath starts, and it is over.</summary>
        public long ScheduledMs { get; internal set; }
        public long ImpactMs { get; internal set; }
        public long AftermathMs { get; internal set; }
        public long OverMs { get; internal set; }

        /// <summary>
        /// When the city was warned (sirens, a forecast), calendar ms, or
        /// long.MinValue when it was not. Warning systems (#357) set it
        /// through <see cref="DisasterScheduler.Warn"/>.
        /// </summary>
        public long WarnedMs { get; internal set; } = long.MinValue;

        public bool Warned => WarnedMs != long.MinValue;

        /// <summary>What it cost so far.</summary>
        public DisasterToll Toll;

        /// <summary>The kind's own state for this disaster (saved through <see cref="DisasterKind.WriteData"/>).</summary>
        public object Data;

        /// <summary>The player's name of its kind (translated), or its id when the kind is gone.</summary>
        public string Name => Kind != null ? Translations.T(Kind.Name) : KindId;

        public bool Active => Phase != DisasterPhase.Over;

        /// <summary>How hard it hits at a point now, 0 to 1 (<see cref="DisasterKind.IntensityAt"/>).</summary>
        public float IntensityAt(float x, float z, long nowMs) => Kind?.IntensityAt(this, x, z, nowMs) ?? 0f;

        /// <summary>How far it reaches, metres.</summary>
        public float RadiusM => Place.RadiusM > 0 ? Place.RadiusM : Kind?.RadiusM(Severity) ?? 0f;

        public override string ToString() => $"{KindId}#{Id} {Phase} {Severity:0.00}";
    }

    /// <summary>What happened to a disaster (<see cref="DisasterEvent.What"/>).</summary>
    public enum DisasterEventKind : byte
    {
        /// <summary>Made (natural, by hand, chained): it is in its warning phase.</summary>
        Scheduled = 0,

        /// <summary>The city was warned (<see cref="DisasterScheduler.Warn"/>).</summary>
        Warned = 1,

        /// <summary>It strikes.</summary>
        Impact = 2,

        /// <summary>It stopped striking.</summary>
        Aftermath = 3,

        /// <summary>It is over.</summary>
        Over = 4,

        /// <summary>A toll was reported (<see cref="DisasterEvent.Toll"/> is what was added).</summary>
        Toll = 5,
    }

    /// <summary>One thing that happened to a disaster, raised to <see cref="DisasterScheduler.Raised"/> and <see cref="DisasterEvents.Raised"/>.</summary>
    public readonly struct DisasterEvent
    {
        public readonly DisasterEventKind What;
        public readonly Disaster Disaster;
        public readonly long NowMs;

        /// <summary>For <see cref="DisasterEventKind.Toll"/>: what was added.</summary>
        public readonly DisasterToll Toll;

        public DisasterEvent(DisasterEventKind what, Disaster disaster, long nowMs, DisasterToll toll = default)
        {
            What = what;
            Disaster = disaster;
            NowMs = nowMs;
            Toll = toll;
        }
    }

    /// <summary>
    /// Every scheduler's events, for systems that follow disasters whatever
    /// map is open (warnings, evacuation, response, damage, news). Subscribe
    /// in OnCreate, unsubscribe in OnDestroy. Raised on the main thread, in
    /// the simulation step, in a fixed order.
    /// </summary>
    public static class DisasterEvents
    {
        public static event Action<DisasterEvent> Raised;

        internal static void Raise(in DisasterEvent e) => Raised?.Invoke(e);

        /// <summary>Drops every subscriber (domain reload).</summary>
        public static void Clear() => Raised = null;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Clear();
    }

    /// <summary>How disasters happen in this game: from the setup (<c>GameSetup.Disasters</c>, <c>DisasterFrequency</c>), the ruleset and the cheats.</summary>
    public struct DisasterSettings
    {
        /// <summary>Disasters happen by themselves (the setup's "On").</summary>
        public bool Natural;

        /// <summary>The setup's frequency (1 = realistic), times the ruleset's <c>disasters.frequency</c>.</summary>
        public double Frequency;

        /// <summary>God mode disasters (<c>Cheats.GodModeDisasters</c>): any kind may be set off by hand.</summary>
        public bool GodMode;

        /// <summary>The ruleset's multiplier for one kind (<c>disasters.kinds[id]</c>), or null for 1 each.</summary>
        public Func<string, double> KindFactor;

        /// <summary>The player's choice per kind (<c>GameSetup.DisasterKinds</c>, #765, <see cref="DisasterChoices"/>); null or empty: all as usual.</summary>
        public string[] Chosen;

        public static DisasterSettings Off => new DisasterSettings { Natural = false, Frequency = 1d };
    }

    /// <summary>
    /// The disasters of one game (issue #342): the deterministic seeded
    /// scheduler that sets them off at the setup's frequency, the active
    /// ones and their phases, a short history, and their events. Pure; the
    /// simulation's <c>DisasterSession</c> owns the game's one and steps it.
    /// God mode's trigger (issue #343) is <see cref="Start"/> with
    /// <see cref="DisasterOrigin.ByHand"/>. See docs/design/DISASTERS.md.
    /// </summary>
    public sealed class DisasterScheduler
    {
        /// <summary>Random stream of the hourly draws ("DSR" 1). Per kind the key is the hash of its id.</summary>
        public const uint StreamId = 0x44535201u;

        /// <summary>Natural disasters at once, all kinds together (by hand and chained ignore it).</summary>
        public const int MaxNaturalAtOnce = 3;

        /// <summary>Over disasters kept in the history, newest last.</summary>
        public const int HistoryLength = 32;

        /// <summary>Most game hours drawn in one step; a longer jump (the calendar moved on by a command) skips the rest.</summary>
        public const int MaxCatchUpHours = 24 * 366;

        /// <summary>The save format of <see cref="Write"/>.</summary>
        public const int FormatVersion = 1;

        readonly List<Disaster> m_Active = new List<Disaster>();
        readonly List<Disaster> m_History = new List<Disaster>();
        readonly DisasterContext m_Context = new DisasterContext();
        readonly List<DisasterEvent> m_Pending = new List<DisasterEvent>();
        int m_NextId = 1;
        long m_LastHour = long.MinValue;
        long m_LastStepMs = long.MinValue;
        int m_Raising;

        public DisasterScheduler(DisasterRegistry registry = null, uint seed = 0)
        {
            Registry = registry ?? DisasterRegistry.Default;
            Seed = seed;
            m_Context.Scheduler = this;
        }

        public DisasterRegistry Registry { get; }

        /// <summary>The world seed every draw derives from.</summary>
        public uint Seed { get; set; }

        public DisasterSettings Settings { get; set; } = DisasterSettings.Off;

        /// <summary>What the map offers (set by the session; kinds read it). Null: nothing needing a feature happens.</summary>
        public DisasterSite Site { get; set; }

        /// <summary>The disasters coming, striking or in their aftermath, oldest first.</summary>
        public IReadOnlyList<Disaster> Active => m_Active;

        /// <summary>The last <see cref="HistoryLength"/> disasters that are over, oldest first.</summary>
        public IReadOnlyList<Disaster> History => m_History;

        /// <summary>This scheduler's events (also raised to <see cref="DisasterEvents.Raised"/>).</summary>
        public event Action<DisasterEvent> Raised;

        /// <summary>The active disaster with an id, or null.</summary>
        public Disaster Get(int id)
        {
            foreach (Disaster d in m_Active)
            {
                if (d.Id == id) return d;
            }

            return null;
        }

        /// <summary>Active disasters of a kind.</summary>
        public int CountActive(string kindId)
        {
            int n = 0;
            foreach (Disaster d in m_Active)
            {
                if (d.KindId == kindId) n++;
            }

            return n;
        }

        /// <summary>
        /// Disasters a year of a kind with these settings on this map: the
        /// kind's rate here, times the frequency, the ruleset's factor and the
        /// player's choice for the kind; 0 when disasters are off, for a kind
        /// switched off, for god-mode-only kinds and where it cannot happen.
        /// </summary>
        public double YearlyRate(DisasterKind kind)
        {
            DisasterSettings s = Settings;
            if (kind == null || !s.Natural || kind.GodModeOnly) return 0d;
            double rate = kind.RateAt(Site) * Math.Max(0d, s.Frequency);
            if (s.KindFactor != null) rate *= Math.Max(0d, s.KindFactor(kind.Id));
            rate *= ChosenFactor(kind.Id);
            return double.IsNaN(rate) || rate < 0 ? 0d : rate;
        }

        /// <summary>The player's choice for a kind as a factor on how often it happens (#765): 1 as usual, 0 never.</summary>
        public double ChosenFactor(string kindId) => DisasterChoices.PercentOf(Settings.Chosen, kindId) / (double)DisasterChoices.Usual;

        /// <summary>Whether a kind happens in this game at all (#765): by itself, or brought on by another disaster.</summary>
        public bool Allows(string kindId) => DisasterChoices.PercentOf(Settings.Chosen, kindId) > DisasterChoices.Never;

        /// <summary>The chance of a kind in one game hour.</summary>
        public double HourlyChance(DisasterKind kind)
        {
            double rate = YearlyRate(kind);
            return rate <= 0 ? 0d : 1d - Math.Exp(-rate / DisasterTime.HoursPerYear);
        }

        /// <summary>
        /// Why a kind cannot be set off by hand now, or null when it can: god
        /// mode is needed for by-hand disasters (<see cref="DisasterSettings.GodMode"/>).
        /// </summary>
        public string CannotTrigger(string kindId)
        {
            DisasterKind kind = Registry.Get(kindId);
            if (kind == null) return Translations.Mark("There is no such disaster.");
            if (!Settings.GodMode) return Translations.Mark("Disasters can only be set off by hand in god mode.");
            return null;
        }

        // ------------------------------------------------------------------ starting

        /// <summary>
        /// Starts a disaster now: the one entry point for natural, by-hand,
        /// chained and scripted disasters. <paramref name="severity"/> NaN draws
        /// one; a null <paramref name="place"/> lets the kind pick (a place
        /// with radius 0 gets the kind's). It is in its warning phase for the
        /// kind's lead time, then strikes (at once with no lead time). Null,
        /// with <paramref name="reason"/>, when it cannot: an unknown kind, a
        /// chained one of a kind the game has switched off (#765), or nowhere
        /// for it on the map. One set off by hand or by a script, and a natural
        /// one (the draws leave switched-off kinds out; what the game's own
        /// models did is recorded), is not checked. Does not check god mode: callers do
        /// (<see cref="CannotTrigger"/>).
        /// </summary>
        public Disaster Start(string kindId, double severity, DisasterPlace? place, DisasterOrigin origin, long nowMs, out string reason, int causeId = 0)
        {
            reason = null;
            DisasterKind kind = Registry.Get(kindId);
            if (kind == null)
            {
                reason = Translations.Mark("There is no such disaster.");
                return null;
            }

            if (origin == DisasterOrigin.Chained && !Allows(kind.Id))
            {
                reason = Translations.Mark("That disaster is switched off in this game.");
                return null;
            }

            int id = m_NextId;
            DisasterRandom random = DisasterRandom.For(Seed, StreamId + 1, id, DisasterRandom.HashId(kind.Id));
            if (double.IsNaN(severity)) severity = kind.DrawSeverity(ref random);
            severity = DisasterKind.Clamp01(severity);

            DisasterPlace where;
            if (place.HasValue)
            {
                where = place.Value;
                if (!(where.RadiusM > 0)) where.RadiusM = kind.RadiusM(severity);
            }
            else if (!kind.TryPlace(Site, severity, ref random, out where))
            {
                reason = Translations.Mark("There is nowhere on this map for that disaster.");
                return null;
            }

            m_NextId++;
            long lead = Math.Max(0L, kind.LeadTimeMs(severity));
            long impact = Math.Max(0L, kind.ImpactMs(severity));
            long after = Math.Max(0L, kind.AftermathMs(severity));
            var d = new Disaster
            {
                Id = id,
                KindId = kind.Id,
                Kind = kind,
                Severity = severity,
                Place = where,
                Origin = origin,
                CauseId = causeId,
                Phase = DisasterPhase.Warning,
                ScheduledMs = nowMs,
                ImpactMs = nowMs + lead,
                AftermathMs = nowMs + lead + impact,
                OverMs = nowMs + lead + impact + after,
            };
            m_Active.Add(d);

            BeginRaise();
            Context(nowMs, 0);
            Queue(DisasterEventKind.Scheduled, d, nowMs);
            kind.OnScheduled(d, m_Context);
            Advance(d, nowMs);
            EndRaise();
            return d;
        }

        /// <summary>Starts a disaster brought on by another (a tsunami after a quake), from a kind's callback.</summary>
        public Disaster StartChained(Disaster cause, string kindId, double severity, DisasterPlace? place, long nowMs) =>
            Start(kindId, severity, place, DisasterOrigin.Chained, nowMs, out _, cause?.Id ?? 0);

        // ------------------------------------------------------------------ stepping

        /// <summary>
        /// Moves every disaster on to <paramref name="nowMs"/> (phases, the
        /// kinds' steps), then draws the natural ones for each game hour since
        /// the last step. The first step only starts the hour count. Main
        /// thread; call it often (each simulation step or game hour).
        /// </summary>
        public void Step(long nowMs)
        {
            long elapsed = m_LastStepMs == long.MinValue ? 0 : Math.Max(0, nowMs - m_LastStepMs);
            m_LastStepMs = nowMs;
            BeginRaise();

            // Phases and steps, oldest first (a list copy: kinds may start chained disasters).
            Disaster[] active = m_Active.ToArray();
            foreach (Disaster d in active)
            {
                Advance(d, nowMs);
                if (d.Phase == DisasterPhase.Impact || d.Phase == DisasterPhase.Aftermath)
                {
                    Context(nowMs, elapsed);
                    d.Kind?.OnStep(d, m_Context);
                }
            }

            // Natural disasters: one draw per kind per game hour, keyed by (seed, hour, kind).
            long hour = FloorDiv(nowMs, DisasterTime.Hour);
            if (m_LastHour == long.MinValue || hour < m_LastHour) m_LastHour = hour;
            if (hour > m_LastHour)
            {
                long from = Math.Max(m_LastHour + 1, hour - MaxCatchUpHours + 1);
                m_LastHour = hour;
                if (Settings.Natural) Draw(from, hour);
            }

            EndRaise();
        }

        void Draw(long fromHour, long toHour)
        {
            IReadOnlyList<DisasterKind> kinds = Registry.All;
            int n = kinds.Count;
            var chances = new double[n];
            var keys = new uint[n];
            bool any = false;
            for (int k = 0; k < n; k++)
            {
                chances[k] = HourlyChance(kinds[k]);
                keys[k] = DisasterRandom.HashId(kinds[k].Id);
                any |= chances[k] > 0;
            }

            if (!any) return;
            for (long h = fromHour; h <= toHour; h++)
            {
                for (int k = 0; k < n; k++)
                {
                    if (chances[k] <= 0) continue;
                    DisasterRandom draw = DisasterRandom.For(Seed, StreamId, h, keys[k]);
                    if (draw.NextDouble() >= chances[k]) continue;
                    DisasterKind kind = kinds[k];
                    if (CountActive(kind.Id) >= Math.Max(1, kind.MaxActive) || CountNatural() >= MaxNaturalAtOnce) continue;
                    Start(kind.Id, double.NaN, null, DisasterOrigin.Natural, h * DisasterTime.Hour, out _);
                }
            }

            // A disaster drawn in an earlier hour of a long jump catches up to now.
            foreach (Disaster d in m_Active.ToArray()) Advance(d, m_LastStepMs);
        }

        int CountNatural()
        {
            int n = 0;
            foreach (Disaster d in m_Active)
            {
                if (d.Origin == DisasterOrigin.Natural) n++;
            }

            return n;
        }

        /// <summary>Moves a disaster through every phase whose time has come.</summary>
        void Advance(Disaster d, long nowMs)
        {
            while (d.Phase != DisasterPhase.Over)
            {
                long next = d.Phase == DisasterPhase.Warning ? d.ImpactMs : d.Phase == DisasterPhase.Impact ? d.AftermathMs : d.OverMs;
                if (nowMs < next) return;
                Context(nowMs, 0);
                switch (d.Phase)
                {
                    case DisasterPhase.Warning:
                        d.Phase = DisasterPhase.Impact;
                        Queue(DisasterEventKind.Impact, d, nowMs);
                        d.Kind?.OnImpact(d, m_Context);
                        break;
                    case DisasterPhase.Impact:
                        d.Phase = DisasterPhase.Aftermath;
                        Queue(DisasterEventKind.Aftermath, d, nowMs);
                        d.Kind?.OnAftermath(d, m_Context);
                        break;
                    default:
                        d.Phase = DisasterPhase.Over;
                        m_Active.Remove(d);
                        m_History.Add(d);
                        if (m_History.Count > HistoryLength) m_History.RemoveAt(0);
                        Queue(DisasterEventKind.Over, d, nowMs);
                        d.Kind?.OnOver(d, m_Context);
                        break;
                }
            }
        }

        /// <summary>Ends a disaster now, whatever its phase (the console, a scenario). Its kind gets the callbacks it missed.</summary>
        public bool End(int id, long nowMs)
        {
            Disaster d = Get(id);
            if (d == null) return false;
            BeginRaise();
            if (d.ImpactMs > nowMs) d.ImpactMs = nowMs;
            if (d.AftermathMs > nowMs) d.AftermathMs = nowMs;
            if (d.OverMs > nowMs) d.OverMs = nowMs;
            Advance(d, nowMs);
            EndRaise();
            return true;
        }

        /// <summary>Marks a disaster as warned (once; the earliest counts). Warning systems (#357) call it.</summary>
        public void Warn(Disaster d, long nowMs)
        {
            if (d == null || d.Warned || !d.Active) return;
            d.WarnedMs = nowMs;
            BeginRaise();
            Queue(DisasterEventKind.Warned, d, nowMs);
            EndRaise();
        }

        /// <summary>Adds to what a disaster cost (damage #360, response #359, evacuation #358 report here).</summary>
        public void Report(Disaster d, DisasterToll toll, long nowMs)
        {
            if (d == null || toll.IsZero) return;
            d.Toll.Add(toll);
            BeginRaise();
            Queue(DisasterEventKind.Toll, d, nowMs, toll);
            EndRaise();
        }

        void Context(long nowMs, long elapsedMs)
        {
            m_Context.NowMs = nowMs;
            m_Context.ElapsedMs = elapsedMs;
        }

        // Events are queued as the phase changes, before the kind's callback (so a chained disaster's
        // events follow its cause's), and raised once the change is done, in order, never re-entrantly:
        // a subscriber that starts or reports gets its own events after the current ones.
        void BeginRaise() => m_Raising++;

        void Queue(DisasterEventKind what, Disaster d, long nowMs, DisasterToll toll = default) => m_Pending.Add(new DisasterEvent(what, d, nowMs, toll));

        void EndRaise()
        {
            if (--m_Raising > 0) return;
            m_Raising++;
            try
            {
                for (int i = 0; i < m_Pending.Count; i++)
                {
                    DisasterEvent e = m_Pending[i];
                    Raised?.Invoke(e);
                    DisasterEvents.Raise(e);
                }
            }
            finally
            {
                m_Pending.Clear();
                m_Raising--;
            }
        }

        static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        /// <summary>Forgets every disaster (a new game).</summary>
        public void Clear()
        {
            m_Active.Clear();
            m_History.Clear();
            m_Pending.Clear();
            m_NextId = 1;
            m_LastHour = long.MinValue;
            m_LastStepMs = long.MinValue;
        }

        // ------------------------------------------------------------------ saving

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(m_NextId);
            w.Write(m_LastHour);
            w.Write(m_LastStepMs);
            w.Write(m_Active.Count);
            foreach (Disaster d in m_Active) WriteOne(w, d, true);
            w.Write(m_History.Count);
            foreach (Disaster d in m_History) WriteOne(w, d, false);
        }

        public void Read(BinaryReader r)
        {
            Clear();
            int version = r.ReadInt32();
            if (version < 1 || version > FormatVersion) throw new InvalidDataException($"Unknown disaster format {version}.");
            m_NextId = r.ReadInt32();
            m_LastHour = r.ReadInt64();
            m_LastStepMs = r.ReadInt64();
            int active = r.ReadInt32();
            for (int i = 0; i < active; i++) m_Active.Add(ReadOne(r));
            int history = r.ReadInt32();
            for (int i = 0; i < history; i++) m_History.Add(ReadOne(r));
        }

        void WriteOne(BinaryWriter w, Disaster d, bool withData)
        {
            w.Write(d.Id);
            w.Write(d.KindId ?? string.Empty);
            w.Write(d.Severity);
            w.Write(d.Place.X);
            w.Write(d.Place.Z);
            w.Write(d.Place.RadiusM);
            w.Write(d.Place.TargetId);
            w.Write((byte)d.Origin);
            w.Write(d.CauseId);
            w.Write((byte)d.Phase);
            w.Write(d.ScheduledMs);
            w.Write(d.ImpactMs);
            w.Write(d.AftermathMs);
            w.Write(d.OverMs);
            w.Write(d.WarnedMs);
            w.Write(d.Toll.Damaged);
            w.Write(d.Toll.Destroyed);
            w.Write(d.Toll.Deaths);
            w.Write(d.Toll.Injured);
            w.Write(d.Toll.Evacuated);
            w.Write(d.Toll.CostCents);

            // The kind's own state, in a block of its own.
            byte[] data = Array.Empty<byte>();
            if (withData && d.Kind != null)
            {
                using var ms = new MemoryStream();
                using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) d.Kind.WriteData(d, bw);
                data = ms.ToArray();
            }

            w.Write(data.Length);
            w.Write(data);
        }

        Disaster ReadOne(BinaryReader r)
        {
            var d = new Disaster
            {
                Id = r.ReadInt32(),
                KindId = r.ReadString(),
                Severity = r.ReadDouble(),
                Place = new DisasterPlace(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadInt32()),
                Origin = (DisasterOrigin)r.ReadByte(),
                CauseId = r.ReadInt32(),
                Phase = (DisasterPhase)r.ReadByte(),
                ScheduledMs = r.ReadInt64(),
                ImpactMs = r.ReadInt64(),
                AftermathMs = r.ReadInt64(),
                OverMs = r.ReadInt64(),
                WarnedMs = r.ReadInt64(),
            };
            d.Toll = new DisasterToll
            {
                Damaged = r.ReadInt32(),
                Destroyed = r.ReadInt32(),
                Deaths = r.ReadInt32(),
                Injured = r.ReadInt32(),
                Evacuated = r.ReadInt32(),
                CostCents = r.ReadInt64(),
            };
            d.Kind = Registry.Get(d.KindId);
            int length = r.ReadInt32();
            byte[] data = r.ReadBytes(length);
            if (length > 0 && d.Kind != null)
            {
                using var ms = new MemoryStream(data, false);
                using var br = new Saving.BoundedBinaryReader(ms);
                try
                {
                    d.Kind.ReadData(d, br, length);
                }
                catch (EndOfStreamException)
                {
                    d.Data = null;   // an older kind's data: the kind starts it afresh
                }
            }

            return d;
        }
    }
}
