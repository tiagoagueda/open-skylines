using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Roads.Bridges
{
    /// <summary>How a movable bridge opens for boats (#39). Part of the save format.</summary>
    public enum MovableKind : byte
    {
        /// <summary>A fixed bridge: it does not open.</summary>
        None,

        /// <summary>One leaf, or two meeting in the middle, tipping up on counterweights.</summary>
        Bascule,

        /// <summary>The span turns on a pier to lie along the channel.</summary>
        Swing,

        /// <summary>The span rises level between two towers.</summary>
        VerticalLift,
    }

    /// <summary>Where a movable bridge is in its cycle. Part of the save format.</summary>
    public enum MovablePhase : byte
    {
        /// <summary>Down, carrying traffic; boats that fit under it pass.</summary>
        Closed,

        /// <summary>Lights flashing and barriers down; the span clears of traffic.</summary>
        Warning,

        /// <summary>The leaves, span or deck moving open.</summary>
        Opening,

        /// <summary>Open: boats pass; traffic waits at the barriers.</summary>
        Open,

        /// <summary>Moving shut; the barriers rise once it is down.</summary>
        Closing,
    }

    /// <summary>What a boat asking to pass a movable bridge is told (<see cref="MovableBridges.RequestPassage"/>).</summary>
    public enum PassageAnswer : byte
    {
        /// <summary>Go: it fits under the bridge as it is now.</summary>
        Clear,

        /// <summary>Wait clear of the bridge: it is opening for you (or will, when the rules allow).</summary>
        Wait,

        /// <summary>It will never fit, even open (a lift span not high enough), or there is no such bridge.</summary>
        TooTall,
    }

    /// <summary>
    /// When a movable bridge may open (#39), the player's opening rules: on a
    /// boat's request, or only at the times of a timetable; never in its bans
    /// (rush-hour bans are common); kept shut a while between openings so the
    /// road traffic can clear; held shut a little longer for a waiting train
    /// or emergency vehicle. Times are minutes of the day (0 to 1439). Part of
    /// the save format.
    /// </summary>
    public sealed class OpeningRules
    {
        /// <summary>Opens whenever a boat asks (outside the bans); false: only at the <see cref="Timetable"/>'s times.</summary>
        public bool OnRequest = true;

        /// <summary>Minutes of the day it opens at, for the boats waiting then (each opening may start within <see cref="TimetableWindowMinutes"/>).</summary>
        public List<int> Timetable = new List<int>();

        /// <summary>Stretches of the day no opening starts in, from (inclusive) to (exclusive) minutes; one may run over midnight.</summary>
        public List<(int From, int To)> Bans = new List<(int, int)>();

        /// <summary>A train waiting at the barriers, or due over the bridge, holds an opening back (up to <see cref="MaxPriorityHoldSeconds"/>).</summary>
        public bool TrainPriority = true;

        /// <summary>An emergency vehicle on its way holds an opening back (up to <see cref="MaxPriorityHoldSeconds"/>).</summary>
        public bool EmergencyPriority = true;

        /// <summary>Least time down between two openings, seconds, so the queues clear.</summary>
        public int MinClosedSeconds = 300;

        /// <summary>Longest time open, seconds; boats still waiting then wait for the next opening.</summary>
        public int MaxOpenSeconds = 900;

        /// <summary>Longest an opening is held back for priority traffic, seconds.</summary>
        public int MaxPriorityHoldSeconds = 300;

        /// <summary>A timetabled opening may start up to this many minutes after its time.</summary>
        public const int TimetableWindowMinutes = 15;

        public const int MinutesPerDay = 24 * 60;

        /// <summary>The usual rules: on request, any time of day.</summary>
        public static OpeningRules Default() => new OpeningRules();

        /// <summary>On request, but never in the morning and evening rush hours (7:30 to 9:30 and 16:30 to 18:30).</summary>
        public static OpeningRules RushHourBan()
        {
            var r = new OpeningRules();
            r.Bans.Add((7 * 60 + 30, 9 * 60 + 30));
            r.Bans.Add((16 * 60 + 30, 18 * 60 + 30));
            return r;
        }

        public OpeningRules Clone()
        {
            var c = (OpeningRules)MemberwiseClone();
            c.Timetable = new List<int>(Timetable);
            c.Bans = new List<(int, int)>(Bans);
            return c;
        }

        /// <summary>Whether a minute of the day falls in a ban.</summary>
        public bool Banned(int minute)
        {
            minute = Wrap(minute);
            foreach ((int from, int to) in Bans)
            {
                bool inside = from <= to ? minute >= from && minute < to : minute >= from || minute < to;
                if (inside) return true;
            }

            return false;
        }

        /// <summary>Whether an opening may start at this minute of the day: not in a ban, and on request or within a timetable slot.</summary>
        public bool MayOpenAt(int minute)
        {
            minute = Wrap(minute);
            if (Banned(minute)) return false;
            if (OnRequest) return true;
            foreach (int slot in Timetable)
            {
                int after = Wrap(minute - slot);
                if (after < TimetableWindowMinutes) return true;
            }

            return false;
        }

        /// <summary>Puts the rules in range: minutes of the day, sorted timetable, positive times.</summary>
        public OpeningRules Clean()
        {
            OpeningRules c = Clone();
            c.Timetable = new List<int>();
            foreach (int t in Timetable)
            {
                int m = Wrap(t);
                if (!c.Timetable.Contains(m)) c.Timetable.Add(m);
            }

            c.Timetable.Sort();
            c.Bans = new List<(int, int)>();
            foreach ((int from, int to) in Bans)
            {
                int f = Wrap(from), t = Wrap(to);
                if (f != t) c.Bans.Add((f, t));
            }

            c.MinClosedSeconds = Math.Max(0, Math.Min(4 * 3600, c.MinClosedSeconds));
            c.MaxOpenSeconds = Math.Max(60, Math.Min(4 * 3600, c.MaxOpenSeconds));
            c.MaxPriorityHoldSeconds = Math.Max(0, Math.Min(3600, c.MaxPriorityHoldSeconds));
            return c;
        }

        static int Wrap(int minute) => ((minute % MinutesPerDay) + MinutesPerDay) % MinutesPerDay;

        public void Write(BinaryWriter w)
        {
            w.Write(OnRequest);
            w.Write(TrainPriority);
            w.Write(EmergencyPriority);
            w.Write(MinClosedSeconds);
            w.Write(MaxOpenSeconds);
            w.Write(MaxPriorityHoldSeconds);
            w.Write(Timetable.Count);
            foreach (int t in Timetable) w.Write(t);
            w.Write(Bans.Count);
            foreach ((int from, int to) in Bans)
            {
                w.Write(from);
                w.Write(to);
            }
        }

        public static OpeningRules Read(BinaryReader r)
        {
            var o = new OpeningRules
            {
                OnRequest = r.ReadBoolean(),
                TrainPriority = r.ReadBoolean(),
                EmergencyPriority = r.ReadBoolean(),
                MinClosedSeconds = r.ReadInt32(),
                MaxOpenSeconds = r.ReadInt32(),
                MaxPriorityHoldSeconds = r.ReadInt32(),
            };
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) o.Timetable.Add(r.ReadInt32());
            n = r.ReadInt32();
            for (int i = 0; i < n; i++) o.Bans.Add((r.ReadInt32(), r.ReadInt32()));
            return o.Clean();
        }
    }

    /// <summary>
    /// Where a movable bridge stands and how it moves, as found on the map: the
    /// movable span of a road built with the bridge tool, or a structure asset
    /// with a <c>[movable]</c> table (Tower Bridge). World metres; the heading is
    /// the road's, clockwise from +Z.
    /// </summary>
    public struct MovableBridgeSite
    {
        /// <summary>Who it belongs to: <c>road:&lt;segment id&gt;:&lt;span&gt;</c> or <c>asset:&lt;asset&gt;@&lt;x&gt;,&lt;z&gt;</c>; a site is matched by it, then by place.</summary>
        public string Key;

        public MovableKind Kind;

        /// <summary>The middle of the movable span, world metres (Y the road surface).</summary>
        public float X, Y, Z;

        /// <summary>The road's direction across it, degrees clockwise from +Z (north on a real map).</summary>
        public float HeadingDegrees;

        /// <summary>Length of the opening along the road, metres.</summary>
        public float Span;

        /// <summary>Width of the deck, metres: the lanes under its barriers are those within it.</summary>
        public float Width;

        /// <summary>Headroom over still water under it shut, metres.</summary>
        public float ClosedClearance;

        /// <summary>Headroom open, metres; +infinity for a bascule or a swing.</summary>
        public float OpenClearance;

        /// <summary>How far it moves open: a bascule's leaves' angle or a swing's turn, degrees; a lift's rise, metres.</summary>
        public float Motion;

        /// <summary>Seconds of lights and barriers before it moves (at least; it waits for the span to clear).</summary>
        public int WarningSeconds;

        /// <summary>Seconds it takes to open, and to shut.</summary>
        public int RaiseSeconds, LowerSeconds;

        /// <summary>Usual timings and motion for a kind: about a minute and a half to move, a minute of warning.</summary>
        public static MovableBridgeSite Of(MovableKind kind, string key, float x, float y, float z, float heading, float span, float width,
            float closedClearance, float openClearance)
        {
            return new MovableBridgeSite
            {
                Key = key ?? string.Empty,
                Kind = kind,
                X = x,
                Y = y,
                Z = z,
                HeadingDegrees = heading,
                Span = span,
                Width = width,
                ClosedClearance = closedClearance,
                OpenClearance = openClearance,
                Motion = kind == MovableKind.VerticalLift ? Math.Max(0f, openClearance - closedClearance) : kind == MovableKind.Swing ? 90f : 80f,
                WarningSeconds = 60,
                RaiseSeconds = kind == MovableKind.VerticalLift ? 120 : 90,
                LowerSeconds = kind == MovableKind.VerticalLift ? 120 : 90,
            };
        }

        /// <summary>Unit vector along the road (x, z).</summary>
        public readonly (float x, float z) Along
        {
            get
            {
                double a = HeadingDegrees * Math.PI / 180.0;
                return ((float)Math.Sin(a), (float)Math.Cos(a));
            }
        }

        /// <summary>Whether a point (x, z) is on the movable span, within <paramref name="margin"/> metres of its deck.</summary>
        public readonly bool Covers(float x, float z, float margin = 0f)
        {
            (float ax, float az) = Along;
            float dx = x - X, dz = z - Z;
            float along = dx * ax + dz * az, across = -dx * az + dz * ax;
            return Math.Abs(along) <= Span * 0.5f + margin && Math.Abs(across) <= Width * 0.5f + margin;
        }

        internal void Write(BinaryWriter w)
        {
            w.Write(Key ?? string.Empty);
            w.Write((byte)Kind);
            w.Write(X);
            w.Write(Y);
            w.Write(Z);
            w.Write(HeadingDegrees);
            w.Write(Span);
            w.Write(Width);
            w.Write(ClosedClearance);
            w.Write(float.IsPositiveInfinity(OpenClearance) ? -1f : OpenClearance);
            w.Write(Motion);
            w.Write(WarningSeconds);
            w.Write(RaiseSeconds);
            w.Write(LowerSeconds);
        }

        internal static MovableBridgeSite Read(BinaryReader r)
        {
            var s = new MovableBridgeSite
            {
                Key = r.ReadString(),
                Kind = (MovableKind)r.ReadByte(),
                X = r.ReadSingle(),
                Y = r.ReadSingle(),
                Z = r.ReadSingle(),
                HeadingDegrees = r.ReadSingle(),
                Span = r.ReadSingle(),
                Width = r.ReadSingle(),
                ClosedClearance = r.ReadSingle(),
            };
            float open = r.ReadSingle();
            s.OpenClearance = open < 0f ? float.PositiveInfinity : open;
            s.Motion = r.ReadSingle();
            s.WarningSeconds = r.ReadInt32();
            s.RaiseSeconds = r.ReadInt32();
            s.LowerSeconds = r.ReadInt32();
            return s;
        }
    }

    /// <summary>What the traffic on and at a movable bridge is doing this second, for its step.</summary>
    public struct MovableTraffic
    {
        /// <summary>Nobody is on the movable span (it may move).</summary>
        public bool SpanClear;

        /// <summary>A train is waiting at its barriers or coming.</summary>
        public bool TrainWaiting;

        /// <summary>An emergency vehicle is waiting at its barriers or coming.</summary>
        public bool EmergencyWaiting;

        /// <summary>Road users held at its barriers now.</summary>
        public int Held;

        public static MovableTraffic None => new MovableTraffic { SpanClear = true };
    }

    /// <summary>
    /// One movable bridge (#39): its site, opening rules, where it is in its
    /// cycle and the boats that asked it to open, and what its openings have
    /// cost: openings, time the road was shut, boats through and the time they
    /// waited, traffic held. Stepped once a simulated second
    /// (<see cref="Step"/>); deterministic.
    /// </summary>
    public sealed class MovableBridge
    {
        /// <summary>Its number on this map, kept for its life (commands, the console, boats address it by it).</summary>
        public int Id;

        public MovableBridgeSite Site;
        public OpeningRules Rules = OpeningRules.Default();

        public MovablePhase Phase;

        /// <summary>Seconds in the current phase.</summary>
        public int PhaseSeconds;

        /// <summary>How open, 0 shut to 1 fully open (drawing: the leaves' angle, the swing, the lift).</summary>
        public float Openness;

        /// <summary>Seconds since it last came down (counts on while it stays shut).</summary>
        public int ClosedSeconds = int.MaxValue / 2;

        /// <summary>Seconds the current opening has been held back for priority traffic.</summary>
        public int PriorityHeldSeconds;

        /// <summary>Its own clock, seconds stepped.</summary>
        public long Seconds;

        /// <summary>A manual opening asked for (the bridge-keeper, the console): it opens once, as for a boat, and shuts after <see cref="ManualOpenSeconds"/>.</summary>
        public bool ManualRequest;

        /// <summary>How long a manual opening stays open, seconds.</summary>
        public const int ManualOpenSeconds = 120;

        /// <summary>A boat's request is forgotten when it has not asked again for this long, seconds (a boat that turned back).</summary>
        public const int RequestExpirySeconds = 600;

        /// <summary>Boats that asked it to open, by boat id: their air draft and when they first and last asked (<see cref="Seconds"/>).</summary>
        public readonly SortedDictionary<int, (float AirDraft, long Since, long Asked)> Requests = new SortedDictionary<int, (float, long, long)>();

        // What its openings have cost (shown in its panel and the console).
        public int Openings;
        public long StoppedSeconds;
        public int BoatsPassed;
        public long BoatWaitSeconds;
        public long VehicleSecondsHeld;
        public int PeakHeld;

        /// <summary>Road and rail traffic and people on foot wait at its barriers.</summary>
        public bool TrafficStopped => Phase != MovablePhase.Closed;

        /// <summary>Whether a boat this tall (air draft above the water, metres) fits under it as it is now.</summary>
        public bool Passable(float airDraft) =>
            airDraft <= Site.ClosedClearance || (Phase == MovablePhase.Open && airDraft <= Site.OpenClearance);

        /// <summary>Whether a boat this tall needs it to open.</summary>
        public bool NeedsOpening(float airDraft) => airDraft > Site.ClosedClearance;

        /// <summary>A boat's request answered (the boat-request hook; see <see cref="MovableBridges.RequestPassage"/>).</summary>
        public PassageAnswer Request(int boat, float airDraft)
        {
            if (airDraft > Site.OpenClearance) return PassageAnswer.TooTall;
            if (!NeedsOpening(airDraft))
            {
                return PassageAnswer.Clear;
            }

            if (Requests.TryGetValue(boat, out (float AirDraft, long Since, long Asked) r))
            {
                Requests[boat] = (Math.Max(r.AirDraft, airDraft), r.Since, Seconds);
            }
            else
            {
                Requests[boat] = (airDraft, Seconds, Seconds);
            }

            return Passable(airDraft) ? PassageAnswer.Clear : PassageAnswer.Wait;
        }

        /// <summary>A boat is through (or gave up): its request is done.</summary>
        public void Passed(int boat, bool through = true)
        {
            if (Requests.Remove(boat) && through) BoatsPassed++;
        }

        /// <summary>
        /// One simulated second: the bridge's cycle with the traffic at it and
        /// the time of day (minutes, 0 to 1439). Shut, it starts an opening when
        /// a boat waits and the rules allow; it lowers its barriers and waits
        /// for the span to clear, opens, stays open while boats pass (no longer
        /// than the rules allow), and shuts.
        /// </summary>
        public void Step(int minuteOfDay, in MovableTraffic traffic)
        {
            Seconds++;
            ExpireRequests();
            if (TrafficStopped)
            {
                StoppedSeconds++;
                VehicleSecondsHeld += Math.Max(0, traffic.Held);
                PeakHeld = Math.Max(PeakHeld, traffic.Held);
            }

            foreach (KeyValuePair<int, (float AirDraft, long Since, long Asked)> r in Requests)
            {
                if (!Passable(r.Value.AirDraft)) BoatWaitSeconds++;
            }

            switch (Phase)
            {
                case MovablePhase.Closed:
                    ClosedSeconds = ClosedSeconds >= int.MaxValue / 2 ? ClosedSeconds : ClosedSeconds + 1;
                    if (!Wanted || ClosedSeconds < Rules.MinClosedSeconds || !Rules.MayOpenAt(minuteOfDay))
                    {
                        PriorityHeldSeconds = 0;
                        break;
                    }

                    bool priority = (Rules.TrainPriority && traffic.TrainWaiting) || (Rules.EmergencyPriority && traffic.EmergencyWaiting);
                    if (priority && PriorityHeldSeconds < Rules.MaxPriorityHoldSeconds)
                    {
                        PriorityHeldSeconds++;
                        break;
                    }

                    PriorityHeldSeconds = 0;
                    Enter(MovablePhase.Warning);
                    Openings++;
                    break;

                case MovablePhase.Warning:
                    PhaseSeconds++;
                    if (PhaseSeconds >= Math.Max(1, Site.WarningSeconds) && traffic.SpanClear) Enter(MovablePhase.Opening);
                    break;

                case MovablePhase.Opening:
                    PhaseSeconds++;
                    Openness = Math.Min(1f, PhaseSeconds / (float)Math.Max(1, Site.RaiseSeconds));
                    if (Openness >= 1f) Enter(MovablePhase.Open);
                    break;

                case MovablePhase.Open:
                    PhaseSeconds++;
                    Openness = 1f;
                    if (ManualRequest && PhaseSeconds >= ManualOpenSeconds) ManualRequest = false;
                    if (!Wanted || PhaseSeconds >= Rules.MaxOpenSeconds)
                    {
                        ManualRequest = false;
                        Enter(MovablePhase.Closing);
                    }

                    break;

                case MovablePhase.Closing:
                    PhaseSeconds++;
                    Openness = Math.Max(0f, 1f - PhaseSeconds / (float)Math.Max(1, Site.LowerSeconds));
                    if (Openness <= 0f)
                    {
                        Enter(MovablePhase.Closed);
                        ClosedSeconds = 0;
                    }

                    break;
            }
        }

        /// <summary>Whether anything wants it open: a boat that does not fit under it shut, or a manual opening.</summary>
        public bool Wanted => ManualRequest || Requests.Count > 0;

        void Enter(MovablePhase phase)
        {
            Phase = phase;
            PhaseSeconds = 0;
        }

        void ExpireRequests()
        {
            List<int> stale = null;
            foreach (KeyValuePair<int, (float AirDraft, long Since, long Asked)> r in Requests)
            {
                if (Seconds - r.Value.Asked > RequestExpirySeconds) (stale ??= new List<int>()).Add(r.Key);
            }

            if (stale == null) return;
            foreach (int boat in stale) Requests.Remove(boat);
        }

        /// <summary>The leaves' angle (bascule), the turn (swing), degrees; or the rise (lift), metres; at this openness.</summary>
        public float MotionNow => Site.Motion * Openness;

        internal void Write(BinaryWriter w)
        {
            w.Write(Id);
            Site.Write(w);
            Rules.Write(w);
            w.Write((byte)Phase);
            w.Write(PhaseSeconds);
            w.Write(Openness);
            w.Write(ClosedSeconds);
            w.Write(PriorityHeldSeconds);
            w.Write(Seconds);
            w.Write(ManualRequest);
            w.Write(Requests.Count);
            foreach (KeyValuePair<int, (float AirDraft, long Since, long Asked)> r in Requests)
            {
                w.Write(r.Key);
                w.Write(r.Value.AirDraft);
                w.Write(r.Value.Since);
                w.Write(r.Value.Asked);
            }

            w.Write(Openings);
            w.Write(StoppedSeconds);
            w.Write(BoatsPassed);
            w.Write(BoatWaitSeconds);
            w.Write(VehicleSecondsHeld);
            w.Write(PeakHeld);
        }

        internal static MovableBridge Read(BinaryReader r)
        {
            var b = new MovableBridge
            {
                Id = r.ReadInt32(),
                Site = MovableBridgeSite.Read(r),
                Rules = OpeningRules.Read(r),
                Phase = (MovablePhase)r.ReadByte(),
                PhaseSeconds = r.ReadInt32(),
                Openness = r.ReadSingle(),
                ClosedSeconds = r.ReadInt32(),
                PriorityHeldSeconds = r.ReadInt32(),
                Seconds = r.ReadInt64(),
                ManualRequest = r.ReadBoolean(),
            };
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                int boat = r.ReadInt32();
                b.Requests[boat] = (r.ReadSingle(), r.ReadInt64(), r.ReadInt64());
            }

            b.Openings = r.ReadInt32();
            b.StoppedSeconds = r.ReadInt64();
            b.BoatsPassed = r.ReadInt32();
            b.BoatWaitSeconds = r.ReadInt64();
            b.VehicleSecondsHeld = r.ReadInt64();
            b.PeakHeld = r.ReadInt32();
            return b;
        }
    }

    /// <summary>
    /// Every movable bridge on the map (#39), in id order, and the hook boats
    /// call (#214): a boat that finds a bridge on its way (<see cref="OnPath"/>)
    /// asks to pass (<see cref="RequestPassage"/>) each time it plans or moves,
    /// waits clear of the bridge while the answer is <see cref="PassageAnswer.Wait"/>,
    /// goes on <see cref="PassageAnswer.Clear"/>, and says when it is through
    /// (<see cref="BoatPassed"/>) so the bridge can shut. A request a boat stops
    /// renewing lapses after ten minutes. Plain arithmetic, no Unity types; the
    /// simulation keeps one (<c>MovableBridgeSystem</c>), finds the sites, steps
    /// it once a second and puts the barriers on the lanes; saved whole
    /// (<c>roads.movable-bridges</c>).
    /// </summary>
    public sealed class MovableBridges
    {
        public const int Version = 1;

        readonly List<MovableBridge> m_Bridges = new List<MovableBridge>();

        /// <summary>The number the next new bridge gets.</summary>
        public int NextId { get; private set; } = 1;

        /// <summary>Changes whenever a bridge is added or removed.</summary>
        public uint Revision { get; private set; }

        public IReadOnlyList<MovableBridge> All => m_Bridges;

        public int Count => m_Bridges.Count;

        /// <summary>A bridge by its number; null when there is none.</summary>
        public MovableBridge Find(int id)
        {
            foreach (MovableBridge b in m_Bridges)
            {
                if (b.Id == id) return b;
            }

            return null;
        }

        /// <summary>The bridge whose middle is nearest a point (x, z), within <paramref name="radius"/> metres; null when none.</summary>
        public MovableBridge Nearest(float x, float z, float radius)
        {
            MovableBridge best = null;
            float bestD = radius * radius;
            foreach (MovableBridge b in m_Bridges)
            {
                float dx = b.Site.X - x, dz = b.Site.Z - z, d = dx * dx + dz * dz;
                if (d <= bestD)
                {
                    best = b;
                    bestD = d;
                }
            }

            return best;
        }

        /// <summary>
        /// Follows the map: <paramref name="sites"/> are the movable spans found
        /// on it now. One already known (by its key, or else of the same kind
        /// within 3 m) keeps its number, rules, state and counts and takes the
        /// new site; a new one is added shut; one gone is dropped with its
        /// boats' requests. Returns whether the set of bridges changed.
        /// </summary>
        public bool Sync(IEnumerable<MovableBridgeSite> sites)
        {
            var wanted = new List<MovableBridgeSite>(sites ?? Array.Empty<MovableBridgeSite>());
            wanted.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            var kept = new List<MovableBridge>();
            var left = new List<MovableBridge>(m_Bridges);
            var fresh = new List<MovableBridgeSite>();
            foreach (MovableBridgeSite s in wanted)
            {
                int k = left.FindIndex(b => b.Site.Key == s.Key && b.Site.Kind == s.Kind);
                if (k < 0) k = left.FindIndex(b => b.Site.Kind == s.Kind && Near(b.Site, s, 3f));
                if (k < 0)
                {
                    fresh.Add(s);
                    continue;
                }

                MovableBridge b = left[k];
                left.RemoveAt(k);
                b.Site = s;
                kept.Add(b);
            }

            bool changed = left.Count > 0 || fresh.Count > 0;
            foreach (MovableBridgeSite s in fresh)
            {
                kept.Add(new MovableBridge { Id = NextId++, Site = s });
            }

            kept.Sort((a, b) => a.Id.CompareTo(b.Id));
            m_Bridges.Clear();
            m_Bridges.AddRange(kept);
            if (changed) Revision++;
            return changed;
        }

        static bool Near(in MovableBridgeSite a, in MovableBridgeSite b, float metres)
        {
            float dx = a.X - b.X, dz = a.Z - b.Z;
            return dx * dx + dz * dz <= metres * metres;
        }

        /// <summary>
        /// The boat-request hook (#214): boat <paramref name="boat"/>, its air
        /// draft (height above the water, metres), asks to pass bridge
        /// <paramref name="bridge"/>. Clear: go. Wait: keep clear, it opens when
        /// its rules allow (ask again as you wait). TooTall: it will never fit,
        /// or there is no such bridge: find another way.
        /// </summary>
        public PassageAnswer RequestPassage(int bridge, int boat, float airDraft)
        {
            MovableBridge b = Find(bridge);
            return b == null ? PassageAnswer.TooTall : b.Request(boat, airDraft);
        }

        /// <summary>Boat <paramref name="boat"/> is through bridge <paramref name="bridge"/> (or turned back: <paramref name="through"/> false).</summary>
        public void BoatPassed(int bridge, int boat, bool through = true) => Find(bridge)?.Passed(boat, through);

        /// <summary>Forgets every request of a boat (it is gone).</summary>
        public void ForgetBoat(int boat)
        {
            foreach (MovableBridge b in m_Bridges) b.Passed(boat, through: false);
        }

        /// <summary>
        /// The movable bridges a boat going straight from (x0, z0) to (x1, z1)
        /// passes under, nearest first: those whose road it crosses on the
        /// movable span. Adds their numbers to <paramref name="into"/>.
        /// </summary>
        public void OnPath(float x0, float z0, float x1, float z1, List<int> into)
        {
            var found = new List<(float t, int id)>();
            foreach (MovableBridge b in m_Bridges)
            {
                if (Crosses(b.Site, x0, z0, x1, z1, out float t)) found.Add((t, b.Id));
            }

            found.Sort((a, c) => a.t != c.t ? a.t.CompareTo(c.t) : a.id.CompareTo(c.id));
            foreach ((float _, int id) in found) into.Add(id);
        }

        /// <summary>Whether a straight course crosses the bridge's road on its movable span, and how far along the course (0 to 1).</summary>
        public static bool Crosses(in MovableBridgeSite s, float x0, float z0, float x1, float z1, out float t)
        {
            t = 0f;
            (float ax, float az) = s.Along;
            // The road's line across the span: from one end of the opening to the other.
            float hx = ax * s.Span * 0.5f, hz = az * s.Span * 0.5f;
            float px = s.X - hx, pz = s.Z - hz, qx = 2f * hx, qz = 2f * hz;
            float rx = x1 - x0, rz = z1 - z0;
            float denom = rx * qz - rz * qx;
            if (Math.Abs(denom) < 1e-6f) return false;
            float wx = px - x0, wz = pz - z0;
            float tc = (wx * qz - wz * qx) / denom; // along the course
            float u = (wx * rz - wz * rx) / denom;  // along the road's line
            if (tc < 0f || tc > 1f || u < 0f || u > 1f) return false;
            t = tc;
            return true;
        }

        /// <summary>Asks bridge <paramref name="bridge"/> to open once (the bridge-keeper, the console). False when there is no such bridge.</summary>
        public bool OpenOnce(int bridge)
        {
            MovableBridge b = Find(bridge);
            if (b == null) return false;
            b.ManualRequest = true;
            return true;
        }

        /// <summary>Sets a bridge's opening rules (cleaned). False when there is no such bridge.</summary>
        public bool SetRules(int bridge, OpeningRules rules)
        {
            MovableBridge b = Find(bridge);
            if (b == null || rules == null) return false;
            b.Rules = rules.Clean();
            return true;
        }

        /// <summary>Steps every bridge one second, in id order, each with its traffic (<paramref name="traffic"/>; none when null).</summary>
        public void Step(int minuteOfDay, Func<MovableBridge, MovableTraffic> traffic = null)
        {
            foreach (MovableBridge b in m_Bridges)
            {
                b.Step(minuteOfDay, traffic != null ? traffic(b) : MovableTraffic.None);
            }
        }

        /// <summary>No bridges (a new game).</summary>
        public void Clear()
        {
            m_Bridges.Clear();
            NextId = 1;
            Revision++;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Version);
            w.Write(NextId);
            w.Write(m_Bridges.Count);
            foreach (MovableBridge b in m_Bridges) b.Write(w);
        }

        public void Read(BinaryReader r)
        {
            int version = r.ReadInt32();
            if (version < 1 || version > Version) throw new InvalidDataException($"movable bridges: version {version} is newer than this game's {Version}");
            m_Bridges.Clear();
            NextId = r.ReadInt32();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                MovableBridge b = MovableBridge.Read(r);
                m_Bridges.Add(b);
                NextId = Math.Max(NextId, b.Id + 1);
            }

            m_Bridges.Sort((a, b) => a.Id.CompareTo(b.Id));
            Revision++;
        }
    }
}
