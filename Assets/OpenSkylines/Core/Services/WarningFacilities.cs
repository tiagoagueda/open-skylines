using System;
using System.Collections.Generic;
using OpenSkylines.Core.Disasters;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// What a warning facility does (issue #357, a service type's
    /// <see cref="ServiceType.Warning"/>): the hazards its sensors detect and
    /// how far off, the reach of its sirens, or a civil protection centre
    /// that puts warnings out on radio, television and phones. A type may do
    /// several of these. See docs/design/DISASTERS.md "Warning systems".
    /// </summary>
    public sealed class WarningSpec
    {
        /// <summary>The hazard kinds its sensors detect (<see cref="HazardKinds"/>), in the order declared; empty for none.</summary>
        public List<string> Senses = new List<string>();

        /// <summary>How far from it a hazard's origin is detected, metres (a river gauge's catchment upstream, a radar's sweep, a seismic network's spacing).</summary>
        public int SenseMetres;

        /// <summary>How far its sirens are heard, metres; 0 for none.</summary>
        public int SirenMetres;

        /// <summary>A civil protection operations centre: warnings reach more of those beyond the sirens, by radio, television and phone alerts.</summary>
        public bool Centre;

        public const int MaxSenseMetres = 500_000;
        public const int MaxSirenMetres = 10_000;

        /// <summary>Null when sound, else why not (for content authors, not translated).</summary>
        public string Check(string owner)
        {
            if (Senses.Count == 0 && SirenMetres == 0 && !Centre) return $"{owner}: a warning facility senses something, has sirens or is a centre";
            foreach (string k in Senses)
            {
                if (!HazardKinds.IsValid(k)) return $"{owner}: warning hazard '{k}' is not a valid name";
            }

            if (Senses.Count > 0 && (SenseMetres < 100 || SenseMetres > MaxSenseMetres)) return $"{owner}: warning sense_range must be 100 m to {MaxSenseMetres / 1000} km";
            if (Senses.Count == 0 && SenseMetres != 0) return $"{owner}: warning sense_range needs senses";
            if (SirenMetres < 0 || SirenMetres > MaxSirenMetres) return $"{owner}: warning sirens must be 0 to {MaxSirenMetres} m";
            return null;
        }

        public bool SensesKind(string kind)
        {
            foreach (string k in Senses)
            {
                if (HazardKinds.Covers(k, kind)) return true;
            }

            return false;
        }
    }

    /// <summary>One warning facility as the warnings see it: a service building whose type has a <see cref="WarningSpec"/>.</summary>
    public readonly struct WarningFacility
    {
        /// <summary>The service building's id.</summary>
        public readonly int Id;
        public readonly float X, Z;
        public readonly WarningSpec Spec;

        /// <summary>Open and staffed to at least <see cref="WarningNetwork.WorkingStaffingBp"/>: a facility short of staff is out of order.</summary>
        public readonly bool Working;

        public WarningFacility(int id, float x, float z, WarningSpec spec, bool working)
        {
            Id = id;
            X = x;
            Z = z;
            Spec = spec;
            Working = working;
        }
    }

    /// <summary>
    /// The city's warning facilities (issue #357): built from the service
    /// buildings (<see cref="ServicePoint"/>) whose types have a
    /// <see cref="WarningSpec"/>, in building id order. Answers which sensor
    /// detects a hazard, which sirens are heard over an area and whether a
    /// civil protection centre is working. Pure and deterministic.
    /// </summary>
    public sealed class WarningNetwork
    {
        /// <summary>A facility staffed below this share (basis points) is out of order.</summary>
        public const int WorkingStaffingBp = 5000;

        readonly List<WarningFacility> m_Facilities = new List<WarningFacility>();

        /// <summary>No facilities: only the national services' notices.</summary>
        public static readonly WarningNetwork None = new WarningNetwork();

        /// <summary>Every warning facility, working or not, by building id.</summary>
        public IReadOnlyList<WarningFacility> Facilities => m_Facilities;

        public static WarningNetwork From(IEnumerable<ServicePoint> buildings, ServiceRegistry registry)
        {
            var network = new WarningNetwork();
            if (buildings == null || registry == null) return network;
            foreach (ServicePoint p in buildings)
            {
                WarningSpec spec = registry.Find(p.TypeKey)?.Warning;
                if (spec == null) continue;
                network.m_Facilities.Add(new WarningFacility(p.Id, p.X, p.Z, spec, p.Open && p.StaffingBp >= WorkingStaffingBp));
            }

            network.m_Facilities.Sort((a, b) => a.Id.CompareTo(b.Id));
            return network;
        }

        /// <summary>Adds a facility (tests, scripts); keeps the id order.</summary>
        public void Add(WarningFacility f)
        {
            m_Facilities.Add(f);
            m_Facilities.Sort((a, b) => a.Id.CompareTo(b.Id));
        }

        /// <summary>The working sensor nearest a hazard's origin that detects its kind within its range (ties by id), or 0.</summary>
        public int SensorFor(string kind, float x, float z)
        {
            int best = 0;
            double bestD = double.MaxValue;
            foreach (WarningFacility f in m_Facilities)
            {
                if (!f.Working || !f.Spec.SensesKind(kind)) continue;
                double d = Distance(f.X, f.Z, x, z);
                if (d > f.Spec.SenseMetres || d >= bestD) continue;
                best = f.Id;
                bestD = d;
            }

            return best;
        }

        /// <summary>The working sirens heard anywhere within <paramref name="radius"/> of (x, z), by id.</summary>
        public List<WarningFacility> SirensOver(float x, float z, float radius)
        {
            var list = new List<WarningFacility>();
            foreach (WarningFacility f in m_Facilities)
            {
                if (f.Working && f.Spec.SirenMetres > 0 && Distance(f.X, f.Z, x, z) <= f.Spec.SirenMetres + Math.Max(0f, radius)) list.Add(f);
            }

            return list;
        }

        /// <summary>Whether a working siren is heard at (x, z).</summary>
        public bool HeardAt(float x, float z)
        {
            foreach (WarningFacility f in m_Facilities)
            {
                if (f.Working && f.Spec.SirenMetres > 0 && Distance(f.X, f.Z, x, z) <= f.Spec.SirenMetres) return true;
            }

            return false;
        }

        /// <summary>Whether a civil protection centre is working.</summary>
        public bool HasCentre
        {
            get
            {
                foreach (WarningFacility f in m_Facilities)
                {
                    if (f.Working && f.Spec.Centre) return true;
                }

                return false;
            }
        }

        /// <summary>The kinds the working sensors detect anywhere, in <see cref="HazardKinds.All"/> order.</summary>
        public List<string> KindsSensed()
        {
            var list = new List<string>();
            foreach (string k in HazardKinds.All)
            {
                foreach (WarningFacility f in m_Facilities)
                {
                    if (f.Working && f.Spec.SensesKind(k))
                    {
                        list.Add(k);
                        break;
                    }
                }
            }

            return list;
        }

        /// <summary>
        /// The lead a hazard of <paramref name="kind"/> starting at (x, z) would
        /// get now: with a working sensor of that kind in range,
        /// <see cref="WarningRules.SensedLeadSeconds"/>, else the national
        /// services' notice (<see cref="WarningRules.NoticeLeadSeconds"/>).
        /// Disasters ask this to know when to strike after their warning.
        /// </summary>
        public WarningLead LeadFor(string kind, float x, float z)
        {
            if (!WarningRules.Applies(kind)) return default;
            int sensor = SensorFor(kind, x, z);
            return new WarningLead(sensor != 0 ? WarningRules.SensedLeadSeconds(kind) : WarningRules.NoticeLeadSeconds(kind), sensor);
        }

        static double Distance(float ax, float az, float bx, float bz)
        {
            double dx = ax - bx, dz = az - bz;
            return Math.Sqrt(dx * dx + dz * dz);
        }
    }

    /// <summary>The lead a hazard gets (<see cref="WarningNetwork.LeadFor"/>): seconds between the warning and the impact, and the sensor that detected it (0: the national notice only).</summary>
    public readonly struct WarningLead
    {
        public readonly int Seconds;
        public readonly int SensorId;

        public WarningLead(int seconds, int sensorId)
        {
            Seconds = seconds;
            SensorId = sensorId;
        }

        /// <summary>The city's own sensors detected it.</summary>
        public bool Sensed => SensorId != 0;

        /// <summary>Any warning at all comes before the impact.</summary>
        public bool Any => Seconds > 0;
    }
}
