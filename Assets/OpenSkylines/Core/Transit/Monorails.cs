using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// A kind of monorail (issue #199): trains running on a beam held up on
    /// piers above the streets, two beams side by side, one each way. Figures
    /// from straddle-beam lines (Tokyo Haneda, Chongqing, Las Vegas, the ALWEG
    /// type) and suspended ones (Wuppertal's Schwebebahn, Chiba, Dortmund's
    /// H-Bahn).
    /// </summary>
    public sealed class MonorailType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>True: the cars hang under the beam; false: they sit astride it.</summary>
        public bool Suspended;

        /// <summary>Places in each car, seated and standing, and cars in a train.</summary>
        public int CarPlaces;
        public int CarsPerTrain;

        /// <summary>Length of a car, metres.</summary>
        public float CarLengthM;

        /// <summary>Top speed, m/s, and how fast a train speeds up and slows down, m/s².</summary>
        public float TopSpeedMs;
        public float AccelerationMs2;

        /// <summary>Seconds a train stands at a station on the way, and at the end of the line before it crosses to the other beam and sets off back.</summary>
        public int DwellSeconds;
        public int TurnbackSeconds;

        /// <summary>
        /// Usual height of the running surface (the top of the beam; the rail
        /// in it for a suspended line) above the highest ground near each pier,
        /// metres: enough for lorries under a straddling train or under a
        /// hanging car.
        /// </summary>
        public float BeamHeightM;

        /// <summary>Tallest a pier may stand above the ground (or water) at its foot, metres.</summary>
        public float MaxPierHeightM;

        /// <summary>Longest span from pier to pier, metres (one precast beam).</summary>
        public float MaxSpanM;

        /// <summary>Steepest the beam may climb, rise over run.</summary>
        public float MaxGradient;

        /// <summary>Tightest curve of the beam, metres of radius.</summary>
        public float MinCurveRadiusM;

        /// <summary>Metres between the two beams' centres.</summary>
        public float BeamGaugeM;

        /// <summary>A station's footprint, metres: along the line and across it.</summary>
        public float StationLength;
        public float StationWidth;

        /// <summary>Stations of a line stand at least this far apart along the beam, metres.</summary>
        public float MinStationSpacing;

        /// <summary>Stations a line may have, both ends included.</summary>
        public int MaxStations;

        /// <summary>Opening hours, minutes after midnight, every day.</summary>
        public int OpenMinute;
        public int CloseMinute;

        /// <summary>Seconds between trains a new line is given trains for, and the closest the signalling lets them run.</summary>
        public int DefaultHeadwaySeconds;
        public int MinHeadwaySeconds;

        /// <summary>Building, cents: per metre of line (both beams), per pier and per metre of its height, per station, per train.</summary>
        public long BeamCentsPerMetre;
        public long PierCents;
        public long PierCentsPerMetre;
        public long StationCents;
        public long TrainCents;

        /// <summary>Upkeep a year, cents: per metre of line, per station (staff, power for the stations, inspections).</summary>
        public long UpkeepPerMetreYearCents;
        public long StationUpkeepYearCents;

        /// <summary>Traction electricity per train-kilometre, kWh, and the crew aboard each train (0: driverless).</summary>
        public float EnergyKwhPerTrainKm;
        public int CrewPerTrain;

        public int TrainPlaces => CarPlaces * CarsPerTrain;

        public float TrainLengthM => CarLengthM * CarsPerTrain;

        /// <summary>Whether trains run at a minute of the day.</summary>
        public bool OpenAt(int minuteOfDay) => minuteOfDay >= OpenMinute && minuteOfDay < CloseMinute;
    }

    /// <summary>The monorails of the base game. Content definitions will replace this table, as for the other transport facilities.</summary>
    public static class MonorailCatalog
    {
        public const string Straddle = "monorail.straddle";
        public const string Suspended = "monorail.suspended";

        public static readonly IReadOnlyList<MonorailType> Types = new List<MonorailType>
        {
            new MonorailType
            {
                Id = Straddle, Name = Translations.Mark("Straddle-beam monorail"), Suspended = false,
                CarPlaces = 95, CarsPerTrain = 4, CarLengthM = 15f, TopSpeedMs = 22f, AccelerationMs2 = 1f,
                DwellSeconds = 30, TurnbackSeconds = 120,
                BeamHeightM = 10f, MaxPierHeightM = 30f, MaxSpanM = 30f, MaxGradient = 0.06f, MinCurveRadiusM = 100f, BeamGaugeM = 4.5f,
                StationLength = 70f, StationWidth = 18f, MinStationSpacing = 400f, MaxStations = 16,
                OpenMinute = 6 * 60, CloseMinute = 24 * 60, DefaultHeadwaySeconds = 300, MinHeadwaySeconds = 120,
                BeamCentsPerMetre = 4_500_000, PierCents = 30_000_000, PierCentsPerMetre = 1_000_000,
                StationCents = 2_500_000_000, TrainCents = 1_200_000_000,
                UpkeepPerMetreYearCents = 50_000, StationUpkeepYearCents = 80_000_000,
                EnergyKwhPerTrainKm = 8f, CrewPerTrain = 0,
            },
            new MonorailType
            {
                Id = Suspended, Name = Translations.Mark("Suspended monorail"), Suspended = true,
                CarPlaces = 90, CarsPerTrain = 2, CarLengthM = 12f, TopSpeedMs = 16.7f, AccelerationMs2 = 1f,
                DwellSeconds = 25, TurnbackSeconds = 150,
                BeamHeightM = 12f, MaxPierHeightM = 35f, MaxSpanM = 33f, MaxGradient = 0.04f, MinCurveRadiusM = 90f, BeamGaugeM = 5f,
                StationLength = 40f, StationWidth = 14f, MinStationSpacing = 300f, MaxStations = 20,
                OpenMinute = 5 * 60 + 30, CloseMinute = 23 * 60 + 30, DefaultHeadwaySeconds = 240, MinHeadwaySeconds = 90,
                BeamCentsPerMetre = 3_800_000, PierCents = 40_000_000, PierCentsPerMetre = 1_200_000,
                StationCents = 1_500_000_000, TrainCents = 900_000_000,
                UpkeepPerMetreYearCents = 45_000, StationUpkeepYearCents = 60_000_000,
                EnergyKwhPerTrainKm = 5f, CrewPerTrain = 1,
            },
        };

        public static MonorailType Type(string id)
        {
            foreach (MonorailType t in Types)
            {
                if (t.Id == id)
                {
                    return t;
                }
            }

            return null;
        }
    }

    /// <summary>A point the player picks for a monorail: a station, or a bend the beam curves round.</summary>
    public struct MonorailWaypoint
    {
        public float X;
        public float Z;
        public bool Station;

        public MonorailWaypoint(float x, float z, bool station)
        {
            X = x;
            Z = z;
            Station = station;
        }
    }

    /// <summary>
    /// A point of a monorail's beam as built, in order along it: a station, a
    /// pier, or a point of a curve between piers. <see cref="Y"/> is the
    /// running surface's height there.
    /// </summary>
    public struct MonorailSupport
    {
        public float X;
        public float Y;
        public float Z;
        public bool Station;
        public bool Pier;

        public MonorailSupport(float x, float y, float z, bool station, bool pier)
        {
            X = x;
            Y = y;
            Z = z;
            Station = station;
            Pier = pier || station;
        }
    }

    /// <summary>
    /// Where a monorail's beam and piers go, from its stations and bends and
    /// the ground: straight between the points, round each bend on an arc of
    /// the type's least radius, a pier at every station and at even spacing
    /// no longer than a beam may span, each pier tall enough to keep the beam
    /// its height over the highest ground of the spans either side, then
    /// raised where needed so no span is steeper than the trains may climb.
    /// Deterministic: the same points on the same ground give the same beam.
    /// </summary>
    public sealed class MonorailLayout
    {
        /// <summary>Metres between ground samples.</summary>
        public const float Step = 5f;

        /// <summary>Longest a line may be between two stations, metres.</summary>
        public const float MaxSectionMetres = 6000f;

        /// <summary>The sharpest turn at a bend, radians (more turns the line back on itself).</summary>
        public const float MaxBendTurn = (float)(2.0 * Math.PI / 3.0);

        /// <summary>The most the beam may turn at a station, radians: the platforms stand on a straight stretch.</summary>
        public const float MaxStationTurn = (float)(Math.PI / 12.0);

        /// <summary>The angle between points drawn along a curve, radians.</summary>
        public const float ArcStep = (float)(Math.PI / 36.0);

        /// <summary>Stations, piers and points of curves, in order along the line.</summary>
        public readonly List<MonorailSupport> Supports = new List<MonorailSupport>();

        /// <summary>Metres of beam (one way) from each station to the next.</summary>
        public readonly List<float> SectionMetres = new List<float>();

        /// <summary>Total height of the piers between the stations, metres (as planned; 0 for a layout read back with <see cref="Of"/>).</summary>
        public float PierMetres;

        /// <summary>Why it cannot be built (English, marked for translation), or null.</summary>
        public string Problem;

        /// <summary>The section (from station i to i + 1) the problem is in, or -1.</summary>
        public int ProblemSection = -1;

        public bool Ok => Problem == null;

        public int Stations
        {
            get
            {
                int n = 0;
                foreach (MonorailSupport s in Supports) if (s.Station) n++;
                return n;
            }
        }

        /// <summary>Piers between the stations (the stations stand on their own).</summary>
        public int Piers
        {
            get
            {
                int n = 0;
                foreach (MonorailSupport s in Supports) if (s.Pier && !s.Station) n++;
                return n;
            }
        }

        /// <summary>Metres of line, one way.</summary>
        public float BeamMetres
        {
            get
            {
                float m = 0f;
                foreach (float s in SectionMetres) m += s;
                return m;
            }
        }

        /// <summary>What building it with this many trains costs, cents.</summary>
        public long BuildCents(MonorailType type, int trains) =>
            (long)Math.Round(BeamMetres) * type.BeamCentsPerMetre + Piers * type.PierCents + (long)Math.Round(PierMetres) * type.PierCentsPerMetre
            + Stations * type.StationCents + Math.Max(0, trains) * type.TrainCents;

        /// <summary>What it costs to keep a year, cents (the trains' running costs come on top, by the hour).</summary>
        public long UpkeepYearCents(MonorailType type) =>
            (long)Math.Round(BeamMetres) * type.UpkeepPerMetreYearCents + Stations * type.StationUpkeepYearCents;

        /// <summary>The layout of a line as built, from its supports in order.</summary>
        public static MonorailLayout Of(IReadOnlyList<MonorailSupport> supports)
        {
            var layout = new MonorailLayout();
            float metres = 0f;
            for (int i = 0; i < supports.Count; i++)
            {
                layout.Supports.Add(supports[i]);
                if (i == 0)
                {
                    continue;
                }

                metres += Distance(supports[i - 1], supports[i]);
                if (supports[i].Station)
                {
                    layout.SectionMetres.Add(metres);
                    metres = 0f;
                }
            }

            return layout;
        }

        static float Distance(MonorailSupport a, MonorailSupport b)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        void Fail(string problem, int section)
        {
            Problem = problem;
            ProblemSection = section;
        }

        // A point of the centre line on the map, s metres along it.
        struct PathPoint
        {
            public float X;
            public float Z;
            public float S;
            public bool Station;
            public int Section;
        }

        // A support being planned.
        struct Entry
        {
            public float S;
            public float X;
            public float Z;
            public float Y;
            public bool Station;
            public bool Pier;
            public int Section;
            public int Order;
        }

        /// <summary>
        /// Lays a line out through points (stations and bends, in order; the
        /// first and last must be stations) over the ground
        /// (<paramref name="ground"/>: height at x, z; pass the water surface
        /// where it is higher). Always returns a layout; check <see cref="Problem"/>.
        /// </summary>
        public static MonorailLayout Plan(MonorailType type, IReadOnlyList<MonorailWaypoint> points, Func<float, float, float> ground)
        {
            var layout = new MonorailLayout();
            if (type == null)
            {
                layout.Problem = Translations.Mark("Unknown monorail type.");
                return layout;
            }

            int stations = 0;
            if (points != null)
            {
                foreach (MonorailWaypoint p in points) if (p.Station) stations++;
            }

            if (points == null || points.Count < 2 || stations < 2)
            {
                layout.Problem = Translations.Mark("A monorail needs at least two stations.");
                return layout;
            }

            if (!points[0].Station || !points[points.Count - 1].Station)
            {
                layout.Problem = Translations.Mark("A monorail line starts and ends at a station.");
                return layout;
            }

            if (stations > type.MaxStations)
            {
                layout.Problem = Translations.Mark("Too many stations for this monorail.");
                return layout;
            }

            int n = points.Count;
            var section = new int[n];
            for (int i = 1; i < n; i++)
            {
                section[i] = section[i - 1] + (points[i - 1].Station && i - 1 > 0 ? 1 : 0);
            }

            // The legs between the points, and how much of each a bend at either end takes.
            var length = new float[n - 1];
            var ux = new float[n - 1];
            var uz = new float[n - 1];
            for (int i = 0; i + 1 < n; i++)
            {
                float dx = points[i + 1].X - points[i].X, dz = points[i + 1].Z - points[i].Z;
                length[i] = (float)Math.Sqrt(dx * dx + dz * dz);
                if (length[i] < 1f)
                {
                    layout.Fail(Translations.Mark("Two points of the line are on top of each other."), section[i + 1]);
                    return layout;
                }

                ux[i] = dx / length[i];
                uz[i] = dz / length[i];
            }

            var turn = new float[n];
            var tangent = new float[n];
            for (int i = 1; i + 1 < n; i++)
            {
                float dot = Math.Max(-1f, Math.Min(1f, ux[i - 1] * ux[i] + uz[i - 1] * uz[i]));
                turn[i] = (float)Math.Acos(dot);
                if (points[i].Station)
                {
                    if (turn[i] > MaxStationTurn + 1e-4f)
                    {
                        layout.Fail(Translations.Mark("A station must stand on a straight stretch of beam."), section[i + 1]);
                        return layout;
                    }

                    continue;
                }

                if (turn[i] > MaxBendTurn + 1e-4f)
                {
                    layout.Fail(Translations.Mark("The line turns back on itself."), section[i]);
                    return layout;
                }

                tangent[i] = type.MinCurveRadiusM * (float)Math.Tan(turn[i] * 0.5f);
            }

            float halfStation = type.StationLength * 0.5f;
            for (int i = 0; i + 1 < n; i++)
            {
                float need = tangent[i] + tangent[i + 1] + (points[i].Station && tangent[i + 1] > 0f ? halfStation : 0f)
                    + (points[i + 1].Station && tangent[i] > 0f ? halfStation : 0f);
                if (need > length[i] + 0.01f)
                {
                    layout.Fail(Translations.Mark("A bend is too tight for the monorail: move the points further apart."), section[i + 1]);
                    return layout;
                }
            }

            // The centre line: straight legs, an arc round each bend.
            var path = new List<PathPoint>();
            void Add(float x, float z, bool station, int sec)
            {
                float s = 0f;
                if (path.Count > 0)
                {
                    PathPoint last = path[path.Count - 1];
                    float dx = x - last.X, dz = z - last.Z;
                    s = last.S + (float)Math.Sqrt(dx * dx + dz * dz);
                }

                path.Add(new PathPoint { X = x, Z = z, S = s, Station = station, Section = sec });
            }

            Add(points[0].X, points[0].Z, true, 0);
            for (int i = 1; i + 1 < n; i++)
            {
                MonorailWaypoint p = points[i];
                if (p.Station || tangent[i] < 0.01f)
                {
                    Add(p.X, p.Z, p.Station, section[i]);
                    continue;
                }

                float t = tangent[i], r = type.MinCurveRadiusM;
                float ax = p.X - ux[i - 1] * t, az = p.Z - uz[i - 1] * t;
                float dot = ux[i - 1] * ux[i] + uz[i - 1] * uz[i];
                float px = ux[i] - ux[i - 1] * dot, pz = uz[i] - uz[i - 1] * dot;
                float pl = (float)Math.Sqrt(px * px + pz * pz);
                px /= pl;
                pz /= pl;
                float cx = ax + px * r, cz = az + pz * r;
                int m = Math.Max(2, (int)Math.Ceiling(turn[i] / ArcStep));
                for (int k = 0; k <= m; k++)
                {
                    double phi = turn[i] * k / m;
                    float c = (float)Math.Cos(phi), sn = (float)Math.Sin(phi);
                    Add(cx + (ax - cx) * c + ux[i - 1] * r * sn, cz + (az - cz) * c + uz[i - 1] * r * sn, false, section[i]);
                }
            }

            Add(points[n - 1].X, points[n - 1].Z, true, stations - 2);

            var stationAt = new List<int>();
            for (int i = 0; i < path.Count; i++)
            {
                if (path[i].Station) stationAt.Add(i);
            }

            for (int k = 0; k + 1 < stationAt.Count; k++)
            {
                float metres = path[stationAt[k + 1]].S - path[stationAt[k]].S;
                if (metres < type.MinStationSpacing)
                {
                    layout.Fail(Translations.Mark("Two stations are too close together."), k);
                    return layout;
                }

                if (metres > MaxSectionMetres)
                {
                    layout.Fail(Translations.Mark("Two stations are too far apart."), k);
                    return layout;
                }
            }

            (float x, float z) PointAt(float s)
            {
                for (int i = 1; i < path.Count; i++)
                {
                    if (path[i].S >= s)
                    {
                        float span = path[i].S - path[i - 1].S;
                        float f = span > 0f ? (s - path[i - 1].S) / span : 0f;
                        return (path[i - 1].X + (path[i].X - path[i - 1].X) * f, path[i - 1].Z + (path[i].Z - path[i - 1].Z) * f);
                    }
                }

                PathPoint end = path[path.Count - 1];
                return (end.X, end.Z);
            }

            // The supports: every point of the centre line, and piers evenly between the stations.
            var entries = new List<Entry>();
            foreach (PathPoint p in path)
            {
                entries.Add(new Entry { S = p.S, X = p.X, Z = p.Z, Station = p.Station, Pier = p.Station, Section = p.Section, Order = entries.Count });
            }

            for (int k = 0; k + 1 < stationAt.Count; k++)
            {
                float s0 = path[stationAt[k]].S, s1 = path[stationAt[k + 1]].S;
                int count = Math.Max(1, (int)Math.Ceiling((s1 - s0) / type.MaxSpanM - 1e-4f));
                for (int j = 1; j < count; j++)
                {
                    float s = s0 + (s1 - s0) * j / count;
                    int near = -1;
                    for (int e = 0; e < entries.Count; e++)
                    {
                        if (!entries[e].Station && Math.Abs(entries[e].S - s) < 0.5f)
                        {
                            near = e;
                            break;
                        }
                    }

                    if (near >= 0)
                    {
                        Entry hit = entries[near];
                        hit.Pier = true;
                        entries[near] = hit;
                        continue;
                    }

                    (float x, float z) = PointAt(s);
                    entries.Add(new Entry { S = s, X = x, Z = z, Pier = true, Section = k, Order = entries.Count });
                }
            }

            entries.Sort((a, b) => a.S != b.S ? a.S.CompareTo(b.S) : a.Order.CompareTo(b.Order));

            // The piers' heights: over the highest ground of the half spans either side, then no span too steep.
            var piers = new List<int>();
            for (int e = 0; e < entries.Count; e++)
            {
                if (entries[e].Pier) piers.Add(e);
            }

            var y = new float[piers.Count];
            for (int j = 0; j < piers.Count; j++)
            {
                float s = entries[piers[j]].S;
                float lo = j > 0 ? (entries[piers[j - 1]].S + s) * 0.5f : s;
                float hi = j + 1 < piers.Count ? (entries[piers[j + 1]].S + s) * 0.5f : s;
                float highest = float.MinValue;
                for (float q = lo; ; q += Step)
                {
                    float at = Math.Min(q, hi);
                    (float x, float z) = PointAt(at);
                    highest = Math.Max(highest, ground(x, z));
                    if (at >= hi)
                    {
                        break;
                    }
                }

                y[j] = highest + type.BeamHeightM;
            }

            // Raising only: forwards then backwards, so the lower end of every span too steep comes up.
            void Ease()
            {
                for (int j = 1; j < piers.Count; j++)
                {
                    y[j] = Math.Max(y[j], y[j - 1] - type.MaxGradient * (entries[piers[j]].S - entries[piers[j - 1]].S));
                }

                for (int j = piers.Count - 2; j >= 0; j--)
                {
                    y[j] = Math.Max(y[j], y[j + 1] - type.MaxGradient * (entries[piers[j + 1]].S - entries[piers[j]].S));
                }
            }

            Ease();

            // Between two piers the beam runs straight; where it would come lower over the ground than its height, both piers go up.
            for (int pass = 0; pass < 16; pass++)
            {
                bool raised = false;
                for (int j = 1; j < piers.Count; j++)
                {
                    float s0 = entries[piers[j - 1]].S, s1 = entries[piers[j]].S;
                    int samples = Math.Max(2, (int)Math.Ceiling((s1 - s0) / (Step * 0.5f)));
                    float worst = 0f;
                    for (int k = 1; k < samples; k++)
                    {
                        float f = k / (float)samples;
                        (float x, float z) = PointAt(s0 + (s1 - s0) * f);
                        worst = Math.Max(worst, ground(x, z) + type.BeamHeightM - (y[j - 1] + (y[j] - y[j - 1]) * f));
                    }

                    if (worst > 0f)
                    {
                        y[j - 1] += worst + 0.01f;
                        y[j] += worst + 0.01f;
                        raised = true;
                    }
                }

                if (!raised)
                {
                    break;
                }

                Ease();
            }

            float pierMetres = 0f;
            for (int j = 0; j < piers.Count; j++)
            {
                Entry e = entries[piers[j]];
                float height = y[j] - ground(e.X, e.Z);
                if (height > type.MaxPierHeightM + 0.01f)
                {
                    layout.Fail(Translations.Mark("The beam would stand too high here: the ground falls away too far or too steeply."), e.Section);
                    return layout;
                }

                if (!e.Station)
                {
                    pierMetres += height;
                }

                e.Y = y[j];
                entries[piers[j]] = e;
            }

            // Points of curves between piers carry the beam as it runs from one pier to the next.
            int before = 0;
            for (int e = 0; e < entries.Count; e++)
            {
                if (entries[e].Pier)
                {
                    continue;
                }

                while (before + 1 < piers.Count && piers[before + 1] < e) before++;
                Entry a = entries[piers[before]], b = entries[piers[Math.Min(piers.Count - 1, before + 1)]];
                Entry here = entries[e];
                float f = b.S > a.S ? (here.S - a.S) / (b.S - a.S) : 0f;
                here.Y = a.Y + (b.Y - a.Y) * f;
                entries[e] = here;
            }

            foreach (Entry e in entries)
            {
                layout.Supports.Add(new MonorailSupport(e.X, e.Y, e.Z, e.Station, e.Pier));
            }

            MonorailLayout built = Of(layout.Supports);
            layout.SectionMetres.AddRange(built.SectionMetres);
            layout.PierMetres = pierMetres;
            return layout;
        }
    }

    /// <summary>The arithmetic of running a monorail: trips, the round, trains, the line in the journey planner, and costs.</summary>
    public static class Monorails
    {
        /// <summary>Traction electricity, cents per kWh (as the trams and trolleybuses pay).</summary>
        public const long EnergyCentsPerKwh = 15;

        /// <summary>A driver, cents an hour with overheads (as a bus driver).</summary>
        public const long CrewCentsPerHour = 2_800;

        /// <summary>Seconds a train takes from one station to the next: speeding up, at speed, slowing down (or never reaching speed on a short section).</summary>
        public static double TripSeconds(MonorailType type, float lengthM)
        {
            if (type == null || lengthM <= 0f)
            {
                return 0;
            }

            double v = type.TopSpeedMs, a = type.AccelerationMs2;
            return lengthM >= v * v / a ? lengthM / v + v / a : 2 * Math.Sqrt(lengthM / a);
        }

        /// <summary>How far a train has gone <paramref name="seconds"/> into a trip, metres.</summary>
        public static double DistanceAt(MonorailType type, float lengthM, double seconds)
        {
            double total = TripSeconds(type, lengthM);
            if (seconds <= 0 || total <= 0)
            {
                return 0;
            }

            if (seconds >= total)
            {
                return lengthM;
            }

            double v = type.TopSpeedMs, a = type.AccelerationMs2;
            double ramp = Math.Min(v / a, total / 2);
            double top = a * ramp;
            if (seconds <= ramp)
            {
                return 0.5 * a * seconds * seconds;
            }

            if (seconds <= total - ramp)
            {
                return 0.5 * a * ramp * ramp + top * (seconds - ramp);
            }

            double left = total - seconds;
            return lengthM - 0.5 * a * left * left;
        }

        /// <summary>
        /// Seconds a train takes to go out to the far end and back: every
        /// section both ways, a dwell at each station on the way, and the
        /// turn back at either end.
        /// </summary>
        public static double CycleSeconds(MonorailType type, IReadOnlyList<float> sectionMetres)
        {
            if (type == null || sectionMetres == null || sectionMetres.Count == 0)
            {
                return 0;
            }

            double trips = 0;
            foreach (float m in sectionMetres) trips += TripSeconds(type, m);
            return 2 * trips + 2.0 * (sectionMetres.Count - 1) * type.DwellSeconds + 2.0 * type.TurnbackSeconds;
        }

        /// <summary>Most trains a line can run: one every <see cref="MonorailType.MinHeadwaySeconds"/> round the cycle, at least one.</summary>
        public static int MaxTrains(MonorailType type, double cycleSeconds) =>
            type == null || type.MinHeadwaySeconds <= 0 ? 1 : Math.Max(1, (int)Math.Floor(cycleSeconds / type.MinHeadwaySeconds));

        /// <summary>The trains a new line gets: enough for a train every <see cref="MonorailType.DefaultHeadwaySeconds"/> or better.</summary>
        public static int DefaultTrains(MonorailType type, double cycleSeconds) =>
            type == null || type.DefaultHeadwaySeconds <= 0 ? 1 : ClampTrains(type, cycleSeconds, Math.Max(1, (int)Math.Ceiling(cycleSeconds / type.DefaultHeadwaySeconds)));

        /// <summary>A number of trains the line can run (0 or less: the default).</summary>
        public static int ClampTrains(MonorailType type, double cycleSeconds, int trains) =>
            trains <= 0 ? DefaultTrains(type, cycleSeconds) : Math.Min(Math.Max(1, trains), MaxTrains(type, cycleSeconds));

        /// <summary>Seconds between trains at a station with this many trains on the line.</summary>
        public static int HeadwaySeconds(double cycleSeconds, int trains) =>
            trains <= 0 || cycleSeconds <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(cycleSeconds / trains));

        /// <summary>Riders the line can carry an hour each way.</summary>
        public static int CapacityPerHour(MonorailType type, int headwaySeconds) =>
            type == null || headwaySeconds <= 0 ? 0 : type.TrainPlaces * 3600 / headwaySeconds;

        /// <summary>What an hour of service costs, cents: the trains' electricity (each runs the line both ways once a cycle) and their crews.</summary>
        public static long HourCostCents(MonorailType type, float beamMetres, double cycleSeconds, int trains)
        {
            if (type == null || trains <= 0 || cycleSeconds <= 0)
            {
                return 0;
            }

            double kmPerTrain = 2.0 * beamMetres / 1000.0 * 3600.0 / cycleSeconds;
            double energy = trains * kmPerTrain * type.EnergyKwhPerTrainKm * EnergyCentsPerKwh;
            return (long)trains * type.CrewPerTrain * CrewCentsPerHour + (long)Math.Round(energy);
        }

        /// <summary>
        /// The line as passengers see it: out through the stations and back
        /// (a two-way line), each section its trip plus the dwell at the
        /// station at its end.
        /// </summary>
        public static TransitGraph.Line GraphLine(int lineId, MonorailType type, IReadOnlyList<long> stationKeys, IReadOnlyList<float> sectionMetres, int headwaySeconds)
        {
            var def = new TransitLine { Id = lineId, Mode = TransitMode.Monorail, Shape = LineShape.TwoWay, VehicleType = type?.Id };
            def.Outbound.AddRange(stationKeys);
            var seconds = new List<float>();
            var metres = new List<float>();
            int n = sectionMetres.Count;
            for (int i = 0; i < n; i++)
            {
                metres.Add(sectionMetres[i]);
            }

            for (int i = n - 1; i >= 0; i--)
            {
                metres.Add(sectionMetres[i]);
            }

            foreach (float m in metres)
            {
                seconds.Add((float)TripSeconds(type, m) + (type?.DwellSeconds ?? 0));
            }

            return TransitGraph.Line.Of(def, seconds, metres, headwaySeconds);
        }
    }

    /// <summary>
    /// A monorail in motion: its trains go out along one beam, stopping at
    /// every station, cross to the other beam at the far end and come back,
    /// evenly spaced round the cycle, so where each is follows from the clock
    /// alone (nothing to save).
    /// </summary>
    public sealed class MonorailRun
    {
        struct Piece
        {
            public int Path; // the polyline it runs along, or -1 when standing
            public float Seconds;
            public float Length;
            public float FromX, FromY, FromZ, ToX, ToY, ToZ;
            public float Yaw;
        }

        sealed class Polyline
        {
            public readonly List<float> X = new List<float>();
            public readonly List<float> Y = new List<float>();
            public readonly List<float> Z = new List<float>();
            public readonly List<float> S = new List<float>();
            public float Length => S.Count == 0 ? 0f : S[S.Count - 1];
        }

        readonly List<Polyline> m_Paths = new List<Polyline>();
        readonly List<Piece> m_Pieces = new List<Piece>();
        readonly MonorailType m_Type;

        /// <summary>Seconds for a train to go out and back.</summary>
        public double CycleSeconds { get; }

        /// <summary>Trains on the line.</summary>
        public int Trains { get; }

        /// <summary>Seconds between trains at each station.</summary>
        public int HeadwaySeconds => Monorails.HeadwaySeconds(CycleSeconds, Trains);

        /// <summary>The line's run with <paramref name="trains"/> trains (0 or less: the default for its length).</summary>
        public MonorailRun(MonorailType type, IReadOnlyList<MonorailSupport> supports, int trains)
        {
            m_Type = type;
            if (type == null || supports == null || supports.Count < 2)
            {
                return;
            }

            var stations = new List<int>();
            for (int i = 0; i < supports.Count; i++)
            {
                if (supports[i].Station) stations.Add(i);
            }

            if (stations.Count < 2)
            {
                return;
            }

            var outward = new List<Polyline>();
            var back = new List<Polyline>();
            for (int k = 0; k + 1 < stations.Count; k++)
            {
                outward.Add(Offset(supports, stations[k], stations[k + 1]));
            }

            for (int k = stations.Count - 1; k > 0; k--)
            {
                back.Add(Offset(supports, stations[k], stations[k - 1]));
            }

            AddDirection(outward, back[0]);
            AddDirection(back, outward[0]);
            double total = 0;
            foreach (Piece p in m_Pieces) total += p.Seconds;
            CycleSeconds = total;
            Trains = Monorails.ClampTrains(type, total, trains);
        }

        // The beam a train runs on from one station to another, to the right of the centre line.
        Polyline Offset(IReadOnlyList<MonorailSupport> s, int from, int to)
        {
            var line = new Polyline();
            int step = to > from ? 1 : -1;
            float half = m_Type.BeamGaugeM * 0.5f;
            for (int i = from; ; i += step)
            {
                int a = i == from ? i : i - step, b = i == to ? i : i + step;
                float dx = s[b].X - s[a].X, dz = s[b].Z - s[a].Z;
                float len = (float)Math.Sqrt(dx * dx + dz * dz);
                float ux = len > 0f ? dx / len : 0f, uz = len > 0f ? dz / len : 1f;
                float x = s[i].X + uz * half, z = s[i].Z - ux * half;
                float sum = 0f;
                if (line.X.Count > 0)
                {
                    int last = line.X.Count - 1;
                    float ex = x - line.X[last], ey = s[i].Y - line.Y[last], ez = z - line.Z[last];
                    sum = line.S[last] + (float)Math.Sqrt(ex * ex + ey * ey + ez * ez);
                }

                line.X.Add(x);
                line.Y.Add(s[i].Y);
                line.Z.Add(z);
                line.S.Add(sum);
                if (i == to)
                {
                    break;
                }
            }

            return line;
        }

        static float YawAtEnd(Polyline p)
        {
            int n = p.X.Count;
            return n < 2 ? 0f : (float)Math.Atan2(p.X[n - 1] - p.X[n - 2], p.Z[n - 1] - p.Z[n - 2]);
        }

        // One way: each section, then a dwell at the station (or, at the far end, the turn back onto the other beam).
        void AddDirection(List<Polyline> sections, Polyline next)
        {
            for (int k = 0; k < sections.Count; k++)
            {
                Polyline p = sections[k];
                m_Paths.Add(p);
                m_Pieces.Add(new Piece { Path = m_Paths.Count - 1, Length = p.Length, Seconds = (float)Monorails.TripSeconds(m_Type, p.Length) });
                bool last = k == sections.Count - 1;
                Polyline then = last ? next : sections[k + 1];
                int end = p.X.Count - 1;
                m_Pieces.Add(new Piece
                {
                    Path = -1,
                    Seconds = last ? m_Type.TurnbackSeconds : m_Type.DwellSeconds,
                    FromX = p.X[end], FromY = p.Y[end], FromZ = p.Z[end],
                    ToX = then.X[0], ToY = then.Y[0], ToZ = then.Z[0],
                    Yaw = YawAtEnd(p),
                });
            }
        }

        /// <summary>
        /// Where train <paramref name="train"/> is after <paramref name="seconds"/>
        /// of running (its running surface), and which way it faces (radians
        /// about the vertical, 0 along +Z).
        /// </summary>
        public bool TrainAt(int train, double seconds, out float x, out float y, out float z, out float yaw)
        {
            x = y = z = yaw = 0f;
            if (Trains <= 0 || CycleSeconds <= 0 || m_Pieces.Count == 0 || train < 0 || train >= Trains)
            {
                return false;
            }

            double t = (seconds + train * (CycleSeconds / Trains)) % CycleSeconds;
            if (t < 0)
            {
                t += CycleSeconds;
            }

            for (int i = 0; i < m_Pieces.Count; i++)
            {
                Piece p = m_Pieces[i];
                if (t > p.Seconds && i < m_Pieces.Count - 1)
                {
                    t -= p.Seconds;
                    continue;
                }

                if (p.Path < 0)
                {
                    float f = p.Seconds > 0f ? (float)Math.Min(1.0, t / p.Seconds) : 1f;
                    x = p.FromX + (p.ToX - p.FromX) * f;
                    y = p.FromY + (p.ToY - p.FromY) * f;
                    z = p.FromZ + (p.ToZ - p.FromZ) * f;
                    yaw = p.Yaw;
                    return true;
                }

                Along(m_Paths[p.Path], (float)Monorails.DistanceAt(m_Type, p.Length, t), out x, out y, out z, out yaw);
                return true;
            }

            return false;
        }

        static void Along(Polyline p, float d, out float x, out float y, out float z, out float yaw)
        {
            int n = p.X.Count;
            for (int i = 1; i < n; i++)
            {
                if (p.S[i] >= d || i == n - 1)
                {
                    float span = p.S[i] - p.S[i - 1];
                    float f = span > 0f ? Math.Max(0f, Math.Min(1f, (d - p.S[i - 1]) / span)) : 1f;
                    x = p.X[i - 1] + (p.X[i] - p.X[i - 1]) * f;
                    y = p.Y[i - 1] + (p.Y[i] - p.Y[i - 1]) * f;
                    z = p.Z[i - 1] + (p.Z[i] - p.Z[i - 1]) * f;
                    yaw = (float)Math.Atan2(p.X[i] - p.X[i - 1], p.Z[i] - p.Z[i - 1]);
                    return;
                }
            }

            x = p.X[0];
            y = p.Y[0];
            z = p.Z[0];
            yaw = 0f;
        }
    }
}
