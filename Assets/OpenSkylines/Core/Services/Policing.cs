using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// The numbers of the police (issue #285, docs/design/SERVICES.md "Police").
    /// Constants for now; a ruleset could set them.
    /// </summary>
    public static class PoliceRules
    {
        /// <summary>The service category whose buildings answer police calls (<c>services/police.lua</c>; the ruleset's <c>services.police</c> entry).</summary>
        public const string Category = "police";

        /// <summary>The service effect police buildings give: crime (#287, <c>Crime.SafetyEffect</c>) reads it.</summary>
        public const string SafetyEffect = "safety";

        /// <summary>The crime number layer (#287, <c>Crime.LayerName</c>): 0 to 100 per cell.</summary>
        public const string CrimeLayer = "crime";

        /// <summary>Crime index of a cell at its worst.</summary>
        public const float CrimeMax = 100f;

        /// <summary>The dispatcher's handler keys (<see cref="ServiceCall.Kind"/>).</summary>
        public const string IncidentKind = "police.incident";
        public const string PatrolKind = "police.patrol";

        /// <summary>
        /// Calls for the police a game hour from a hectare at crime index 100.
        /// Crime (#287) records about 200 crimes a year per 1000 residents at
        /// 100; at some 100 residents a hectare and about three calls for each
        /// crime recorded that is 0.007 an hour.
        /// </summary>
        public const double CallsPerHectareHourAtMax = 0.007;

        /// <summary>At most this many incidents a game hour, whatever the crime (a city on fire does not flood the queue).</summary>
        public const int MaxIncidentsPerHour = 48;

        /// <summary>Game hours caught up at once (a pace change, a long tick): older ones are skipped.</summary>
        public const int MaxHoursCaughtUp = 4;

        /// <summary>Per cent of incidents that are serious (burglary, robbery) and violent (assault); the rest are minor.</summary>
        public const int SeriousPercent = 25, ViolentPercent = 5;

        /// <summary>An incident nobody answers within this many seconds of the movement clock is given up.</summary>
        public const int IncidentPatienceSeconds = 240;

        /// <summary>Seconds on site at an incident (movement clock); 0: the vehicles' own service time.</summary>
        public const int IncidentSeconds = 0;

        /// <summary>Seconds a patrol car stays at a hotspot before moving on (movement clock).</summary>
        public const int PatrolSeconds = 45;

        /// <summary>Seconds a planned patrol may wait for a car before it is dropped.</summary>
        public const int PatrolPatienceSeconds = 30;

        /// <summary>Patrols are planned this often, seconds of the movement clock.</summary>
        public const int PatrolRoundSeconds = 30;

        /// <summary>Patrols go at most this far from their station, metres (whatever its range).</summary>
        public const float MaxPatrolRadius = 2500f;

        /// <summary>Patrol targets are at least this far apart in one round, metres.</summary>
        public const float PatrolSpacing = 250f;

        /// <summary>Arrest chance when the car is there within <see cref="FastResponseSeconds"/>, and at <see cref="SlowResponseSeconds"/> or later, basis points.</summary>
        public const int FastArrestBp = 7000, SlowArrestBp = 1000;

        public const int FastResponseSeconds = 60, SlowResponseSeconds = 600;

        /// <summary>The police-presence layer: where patrols have been lately (0 to 100), for crime and the map.</summary>
        public const string PresenceLayer = "police-presence";

        public const float PresenceCellMetres = 64f;
        public const float PresenceRadius = 200f;

        /// <summary>Presence a patrol leaves at its stop, and an answered incident.</summary>
        public const float PatrolPresence = 60f, IncidentPresence = 30f;

        /// <summary>Share of presence kept each game day.</summary>
        public const float PresenceKeptPerDay = 0.5f;

        /// <summary>
        /// The chance an answered incident ends in an arrest, basis points:
        /// <see cref="FastArrestBp"/> within <see cref="FastResponseSeconds"/>,
        /// falling straight to <see cref="SlowArrestBp"/> at <see cref="SlowResponseSeconds"/>.
        /// </summary>
        public static int ArrestChanceBp(int responseSeconds)
        {
            if (responseSeconds <= FastResponseSeconds) return FastArrestBp;
            if (responseSeconds >= SlowResponseSeconds) return SlowArrestBp;
            return FastArrestBp - (int)((long)(FastArrestBp - SlowArrestBp) * (responseSeconds - FastResponseSeconds) / (SlowResponseSeconds - FastResponseSeconds));
        }

        /// <summary>The chance, in millionths, that one crime cell has an incident in a game hour.</summary>
        public static int IncidentChancePpm(float crime, float cellSize)
        {
            if (!(crime > 0f)) return 0;
            double hectares = (double)cellSize * cellSize / 10_000.0;
            double chance = Math.Min(1.0, Math.Min(CrimeMax, crime) / CrimeMax * CallsPerHectareHourAtMax * hectares);
            return (int)Math.Round(chance * 1_000_000);
        }

        /// <summary>Patrol cars a building keeps back for calls: half its fleet, rounded down.</summary>
        public static int Reserve(int fleet) => Math.Max(0, fleet) / 2;

        // SplitMix64: the same numbers on every machine.
        internal static ulong Hash(ulong a, ulong b = 0, ulong c = 0, ulong d = 0)
        {
            ulong x = a ^ 0x5851F42D4C957F2DUL;
            x = Mix(x) ^ b;
            x = Mix(x) ^ c;
            x = Mix(x) ^ d;
            return Mix(x);
        }

        static ulong Mix(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }
    }

    /// <summary>How bad an incident is.</summary>
    public enum IncidentSeverity : byte
    {
        /// <summary>Theft, vandalism, a disturbance.</summary>
        Minor = 1,

        /// <summary>Burglary, robbery.</summary>
        Serious = 2,

        /// <summary>Assault.</summary>
        Violent = 3,
    }

    /// <summary>A crime the police are called to (<see cref="PoliceDepartment.Report"/>).</summary>
    public struct PoliceIncident
    {
        /// <summary>Never reused.</summary>
        public long Id;
        public float X, Z;
        public IncidentSeverity Severity;

        /// <summary>The dispatcher job answering it.</summary>
        public long Job;

        /// <summary>Movement-clock tick it was reported.</summary>
        public ulong Tick;
    }

    /// <summary>
    /// An arrest: one offender taken in at an incident. What the courts
    /// (issue #286) hear about through <see cref="PoliceDepartment.Arrested"/>.
    /// </summary>
    public readonly struct PoliceArrest
    {
        public readonly long Incident;
        public readonly float X, Z;
        public readonly IncidentSeverity Severity;

        /// <summary>The police building whose car made it.</summary>
        public readonly int Building;

        /// <summary>Movement-clock tick.</summary>
        public readonly ulong Tick;

        public PoliceArrest(long incident, float x, float z, IncidentSeverity severity, int building, ulong tick)
        {
            Incident = incident;
            X = x;
            Z = z;
            Severity = severity;
            Building = building;
            Tick = tick;
        }
    }

    /// <summary>What the police have done since the game started (saved).</summary>
    public sealed class PoliceStats
    {
        public int Incidents;
        public int Answered;
        public int Arrests;

        /// <summary>Incidents nobody answered: no police at all, or no car free in time.</summary>
        public int Unanswered;
        public int Patrols;

        /// <summary>Movement-clock ticks from report to arrival, summed over <see cref="Answered"/>.</summary>
        public ulong ResponseTicks;

        /// <summary>Mean response, seconds, or 0.</summary>
        public double MeanResponseSeconds => Answered == 0 ? 0 : ResponseTicks / (double)Answered / SimConstants.TicksPerSecond;
    }

    /// <summary>
    /// The police (issue #285, docs/design/SERVICES.md "Police"): turns the
    /// crime layer (#287) into incidents, calls the nearest free patrol car
    /// to each as an emergency (<see cref="ServiceDispatcher"/>, #281), makes
    /// arrests when the car gets there in time (<see cref="Arrested"/>, for
    /// the courts, #286), and between calls sends spare cars to patrol the
    /// worst streets near their stations, leaving police presence behind
    /// (<see cref="PoliceRules.PresenceLayer"/>). The police buildings' standing
    /// effect on crime is their <c>safety</c> coverage, which crime reads
    /// itself. Pure and deterministic (fixed orders, hashed draws from the
    /// world seed); saved with <see cref="Write"/>.
    /// </summary>
    public sealed class PoliceDepartment
    {
        readonly SortedDictionary<long, PoliceIncident> m_Open = new SortedDictionary<long, PoliceIncident>();
        readonly IncidentHandler m_IncidentHandler;
        readonly PatrolHandler m_PatrolHandler;
        long m_NextIncident = 1;

        public PoliceDepartment()
        {
            m_IncidentHandler = new IncidentHandler(this);
            m_PatrolHandler = new PatrolHandler(this);
        }

        public PoliceStats Stats { get; private set; } = new PoliceStats();

        /// <summary>Seed of the draws (the world's); set before the first <see cref="RollIncidents"/>.</summary>
        public uint Seed;

        /// <summary>The last game hour incidents were drawn for, or -1 before the first.</summary>
        public long LastHour { get; set; } = -1;

        /// <summary>Where patrols and answered incidents leave presence; null: nowhere (tests, no map).</summary>
        public NumberLayer Presence;

        /// <summary>
        /// Raised for every arrest, inside the dispatcher's update. The courts
        /// (#286) subscribe when their world is created (code, not state).
        /// </summary>
        public event Action<PoliceArrest> Arrested;

        /// <summary>Incidents reported and not yet over, by id.</summary>
        public IEnumerable<PoliceIncident> Open => m_Open.Values;

        public int OpenCount => m_Open.Count;

        /// <summary>Registers the incident and patrol handlers on <paramref name="dispatcher"/>; again whenever a world starts.</summary>
        public void Attach(ServiceDispatcher dispatcher)
        {
            dispatcher.Handle(PoliceRules.IncidentKind, m_IncidentHandler);
            dispatcher.Handle(PoliceRules.PatrolKind, m_PatrolHandler);
        }

        /// <summary>
        /// Reports a crime: the police are called to it as an emergency.
        /// Crime (#287) or a mod may call it with incidents of its own;
        /// <see cref="RollIncidents"/> draws the ordinary ones. Returns the incident's id.
        /// </summary>
        public long Report(ServiceDispatcher dispatcher, float x, float z, IncidentSeverity severity, ulong tick)
        {
            var incident = new PoliceIncident { Id = m_NextIncident++, X = x, Z = z, Severity = severity, Tick = tick };
            Stats.Incidents++;
            m_Open[incident.Id] = incident;
            incident.Job = dispatcher.Call(new ServiceCall
            {
                Category = PoliceRules.Category,
                Kind = PoliceRules.IncidentKind,
                X = x,
                Z = z,
                Emergency = true,
                ServiceSeconds = PoliceRules.IncidentSeconds,
                Target = incident.Id,
                Amount = (int)severity,
                ExpiresAfterTicks = (ulong)PoliceRules.IncidentPatienceSeconds * SimConstants.TicksPerSecond,
            }, tick);
            m_Open[incident.Id] = incident;
            return incident.Id;
        }

        /// <summary>
        /// Draws the incidents of every game hour since the last, up to
        /// <paramref name="hour"/> (at most <see cref="PoliceRules.MaxHoursCaughtUp"/>),
        /// from the crime layer, and reports them. The first call only sets
        /// the hour. Returns how many were reported.
        /// </summary>
        public int RollIncidents(ServiceDispatcher dispatcher, NumberLayer crime, long hour, ulong tick)
        {
            if (LastHour < 0 || hour < LastHour)
            {
                LastHour = hour;
                return 0;
            }

            long from = Math.Max(LastHour + 1, hour - PoliceRules.MaxHoursCaughtUp + 1);
            LastHour = hour;
            if (crime == null || crime.IsEmpty) return 0;
            int reported = 0;
            for (long h = from; h <= hour; h++)
            {
                foreach ((float x, float z, IncidentSeverity severity) in Draw(crime, Seed, h))
                {
                    Report(dispatcher, x, z, severity, tick);
                    reported++;
                }
            }

            return reported;
        }

        /// <summary>
        /// The incidents of one game hour: each crime cell has one with
        /// <see cref="PoliceRules.IncidentChancePpm"/>, drawn from the seed, the
        /// hour and the cell, in tile then cell order (Z then X).
        /// </summary>
        public static List<(float x, float z, IncidentSeverity severity)> Draw(NumberLayer crime, uint seed, long hour)
        {
            var list = new List<(float, float, IncidentSeverity)>();
            if (crime == null) return list;
            for (int tj = 0; tj < crime.TilesZ; tj++)
            {
                for (int ti = 0; ti < crime.TilesX; ti++)
                {
                    if (!crime.HasTile(ti, tj)) continue;
                    int i0 = ti << NumberLayer.TileShift, j0 = tj << NumberLayer.TileShift;
                    int i1 = Math.Min(crime.CellsX, i0 + NumberLayer.TileSize), j1 = Math.Min(crime.CellsZ, j0 + NumberLayer.TileSize);
                    for (int j = j0; j < j1; j++)
                    {
                        for (int i = i0; i < i1; i++)
                        {
                            int ppm = PoliceRules.IncidentChancePpm(crime.Get(i, j), crime.CellSize);
                            if (ppm <= 0) continue;
                            ulong h = PoliceRules.Hash(seed, (ulong)hour, (ulong)(uint)i, (ulong)(uint)j);
                            if ((int)(h % 1_000_000UL) >= ppm) continue;
                            int kind = (int)((h >> 32) % 100UL);
                            IncidentSeverity severity = kind < PoliceRules.ViolentPercent ? IncidentSeverity.Violent
                                : kind < PoliceRules.ViolentPercent + PoliceRules.SeriousPercent ? IncidentSeverity.Serious
                                : IncidentSeverity.Minor;
                            // Somewhere in the cell, not always its centre.
                            float ox = ((h >> 8) & 0xFF) / 255f - 0.5f, oz = ((h >> 16) & 0xFF) / 255f - 0.5f;
                            list.Add((crime.CellX(i) + ox * crime.CellSize, crime.CellZ(j) + oz * crime.CellSize, severity));
                            if (list.Count >= PoliceRules.MaxIncidentsPerHour) return list;
                        }
                    }
                }
            }

            return list;
        }

        /// <summary>
        /// Sends spare patrol cars out: for each police building (by id) with
        /// more cars at home than its <see cref="PoliceRules.Reserve"/>, one
        /// patrol per spare car to the worst spot within its range (crime less
        /// presence, cells of the crime layer; spots of one round at least
        /// <see cref="PoliceRules.PatrolSpacing"/> apart), or, with no crime
        /// there, a point of its area drawn from the seed. No patrols while
        /// incidents wait for a car. Returns the patrols called.
        /// </summary>
        public int PlanPatrols(ServiceDispatcher dispatcher, IReadOnlyList<ServicePoint> buildings, NumberLayer crime, long round, ulong tick)
        {
            foreach (ServiceJob j in dispatcher.Jobs)
            {
                if (j.Status == ServiceJobStatus.Waiting && j.Call.Category == PoliceRules.Category) return 0;
            }

            var chosen = new List<(float x, float z)>();
            var sorted = new List<ServicePoint>(buildings ?? Array.Empty<ServicePoint>());
            sorted.Sort((a, b) => a.Id.CompareTo(b.Id));
            int called = 0;
            foreach (ServicePoint p in sorted)
            {
                ServiceType type = dispatcher.Registry.Find(p.TypeKey);
                if (type?.Vehicles == null || type.CategoryId != PoliceRules.Category) continue;
                if (type.Vehicles.Flies) continue; // helicopters answer emergencies only (issue #221)
                int fleet = dispatcher.Fleet(p.Id);
                int spare = dispatcher.Free(p.Id) - PoliceRules.Reserve(fleet);
                for (int k = 0; k < spare; k++)
                {
                    if (!PatrolTarget(p, type.RangeMetres, crime, chosen, round, k, out float x, out float z)) break;
                    chosen.Add((x, z));
                    dispatcher.Call(new ServiceCall
                    {
                        Category = PoliceRules.Category,
                        Kind = PoliceRules.PatrolKind,
                        X = x,
                        Z = z,
                        Emergency = false,
                        ServiceSeconds = PoliceRules.PatrolSeconds,
                        Target = p.Id,
                        ExpiresAfterTicks = (ulong)PoliceRules.PatrolPatienceSeconds * SimConstants.TicksPerSecond,
                    }, tick);
                    called++;
                }
            }

            return called;
        }

        bool PatrolTarget(in ServicePoint p, int range, NumberLayer crime, List<(float x, float z)> chosen, long round, int k, out float x, out float z)
        {
            x = z = 0f;
            float r = Math.Max(50f, Math.Min(range, PoliceRules.MaxPatrolRadius));
            if (crime != null && !crime.IsEmpty)
            {
                float best = 0f;
                bool found = false;
                crime.CellOf(p.X - r, p.Z - r, out int i0, out int j0);
                crime.CellOf(p.X + r, p.Z + r, out int i1, out int j1);
                for (int j = j0; j <= j1; j++)
                {
                    float cz = crime.CellZ(j), dz = cz - p.Z;
                    for (int i = i0; i <= i1; i++)
                    {
                        float c = crime.Get(i, j);
                        if (!(c > best)) continue;
                        float cx = crime.CellX(i), dx = cx - p.X;
                        if (dx * dx + dz * dz > r * r) continue;
                        float score = c * (1f - (Presence != null ? Math.Min(100f, Presence.Sample(cx, cz)) / 100f : 0f));
                        if (!(score > best) || Near(chosen, cx, cz)) continue;
                        best = score;
                        x = cx;
                        z = cz;
                        found = true;
                    }
                }

                if (found) return true;
            }

            // No crime about: a beat somewhere in its area.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                ulong h = PoliceRules.Hash(Seed, (ulong)round, (ulong)(uint)p.Id, (ulong)(k * 4 + attempt));
                double angle = (h & 0xFFFF) / 65536.0 * 2 * Math.PI;
                double dist = r * (0.25 + 0.75 * ((h >> 16) & 0xFFFF) / 65536.0);
                x = p.X + (float)(Math.Cos(angle) * dist);
                z = p.Z + (float)(Math.Sin(angle) * dist);
                if (!Near(chosen, x, z)) return true;
            }

            return false;
        }

        static bool Near(List<(float x, float z)> chosen, float x, float z)
        {
            float s2 = PoliceRules.PatrolSpacing * PoliceRules.PatrolSpacing;
            foreach ((float cx, float cz) in chosen)
            {
                float dx = cx - x, dz = cz - z;
                if (dx * dx + dz * dz < s2) return true;
            }

            return false;
        }

        /// <summary>Presence fades: call once a game day.</summary>
        public void FadePresence() => Presence?.Decay(PoliceRules.PresenceKeptPerDay);

        void LeavePresence(float x, float z, float points) =>
            Presence?.Splat(x, z, PoliceRules.PresenceRadius, points, NumberFalloff.Linear, NumberCombine.Max);

        sealed class IncidentHandler : ServiceJobHandler
        {
            readonly PoliceDepartment m_Police;

            public IncidentHandler(PoliceDepartment police) => m_Police = police;

            public override void Arrived(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
            {
                PoliceDepartment d = m_Police;
                d.Stats.Answered++;
                ulong response = tick >= job.CalledTick ? tick - job.CalledTick : 0;
                d.Stats.ResponseTicks += response;
                d.LeavePresence(job.Call.X, job.Call.Z, PoliceRules.IncidentPresence);
                long id = job.Call.Target;
                if (!d.m_Open.TryGetValue(id, out PoliceIncident incident)) return;
                d.m_Open.Remove(id);
                int seconds = (int)Math.Min(int.MaxValue, response / SimConstants.TicksPerSecond);
                ulong roll = PoliceRules.Hash(d.Seed, 0xA77E57UL, (ulong)id);
                if ((int)(roll % 10_000UL) >= PoliceRules.ArrestChanceBp(seconds)) return;
                d.Stats.Arrests++;
                d.Arrested?.Invoke(new PoliceArrest(id, incident.X, incident.Z, incident.Severity, job.Building, tick));
            }

            public override void Failed(ServiceDispatcher dispatcher, ServiceJob job, ServiceJobEnd why, ulong tick)
            {
                if (m_Police.m_Open.Remove(job.Call.Target)) m_Police.Stats.Unanswered++;
            }
        }

        sealed class PatrolHandler : ServiceJobHandler
        {
            readonly PoliceDepartment m_Police;

            public PatrolHandler(PoliceDepartment police) => m_Police = police;

            public override void Arrived(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
            {
                m_Police.Stats.Patrols++;
                m_Police.LeavePresence(job.Call.X, job.Call.Z, PoliceRules.PatrolPresence);
            }
        }

        // ---------------------------------------------------------------- saved games

        /// <summary>Format of <see cref="Write"/>; 1 is the first.</summary>
        public const int SaveVersion = 1;

        /// <summary>Writes the counters, the totals, the hour and every open incident. Not the handlers, the seed or the layers (the presence layer is a saved number layer).</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_NextIncident);
            w.Write(LastHour);
            w.Write(Stats.Incidents);
            w.Write(Stats.Answered);
            w.Write(Stats.Arrests);
            w.Write(Stats.Unanswered);
            w.Write(Stats.Patrols);
            w.Write(Stats.ResponseTicks);
            w.Write(m_Open.Count);
            foreach (PoliceIncident i in m_Open.Values)
            {
                w.Write(i.Id);
                w.Write(i.X);
                w.Write(i.Z);
                w.Write((byte)i.Severity);
                w.Write(i.Job);
                w.Write(i.Tick);
            }
        }

        public void Read(BinaryReader r, int version = SaveVersion)
        {
            Clear();
            m_NextIncident = r.ReadInt64();
            LastHour = r.ReadInt64();
            Stats = new PoliceStats
            {
                Incidents = r.ReadInt32(),
                Answered = r.ReadInt32(),
                Arrests = r.ReadInt32(),
                Unanswered = r.ReadInt32(),
                Patrols = r.ReadInt32(),
                ResponseTicks = r.ReadUInt64(),
            };
            int open = r.ReadInt32();
            for (int k = 0; k < open; k++)
            {
                var i = new PoliceIncident
                {
                    Id = r.ReadInt64(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    Severity = (IncidentSeverity)r.ReadByte(),
                    Job = r.ReadInt64(),
                    Tick = r.ReadUInt64(),
                };
                m_Open[i.Id] = i;
            }
        }

        /// <summary>No incidents, the counters from the start. Keeps the handlers, the subscribers and the seed.</summary>
        public void Clear()
        {
            m_Open.Clear();
            m_NextIncident = 1;
            LastHour = -1;
            Stats = new PoliceStats();
        }

        /// <summary>
        /// Drops open incidents whose dispatcher job is gone (a save whose
        /// dispatcher section was missing), counting them unanswered.
        /// </summary>
        public void Reconcile(ServiceDispatcher dispatcher)
        {
            var gone = new List<long>();
            foreach (PoliceIncident i in m_Open.Values)
            {
                if (dispatcher.Job(i.Job) == null) gone.Add(i.Id);
            }

            foreach (long id in gone)
            {
                m_Open.Remove(id);
                Stats.Unanswered++;
            }
        }
    }
}
