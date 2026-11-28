using System;
using System.Globalization;

namespace OpenSkylines.Core.Rail
{
    /// <summary>
    /// Kind of railway, for rules (gauge, speed, curves, grades, clearance,
    /// who builds it) and the vehicles that may use it. Trams running in a
    /// street are road lanes (LaneType.LightRail); light rail here is track on
    /// its own formation. Append only: part of the save format.
    /// </summary>
    public enum RailKind : byte
    {
        /// <summary>Light rail on its own formation: tight curves, steep grades, 750 V DC overhead.</summary>
        LightRail,
        /// <summary>Metro: grade-separated urban rail, usually third rail.</summary>
        Metro,
        /// <summary>Suburban and regional passenger lines.</summary>
        Commuter,
        /// <summary>Conventional main lines, passenger and freight.</summary>
        Heavy,
        /// <summary>High-speed lines, passenger only, 250 km/h and more.</summary>
        HighSpeed,
        /// <summary>Rack (cog) railway (issue #427): a toothed rack between the rails for gradients up to about 25 % (48 % on the steepest systems), slow; rack trains run on adhesion track too.</summary>
        Rack,
        /// <summary>Maglev guideway (issue #420): magnetic levitation, 400-600 km/h, no wheels on rails, so nothing else runs on it; the guideway powers the trains.</summary>
        Maglev,
        /// <summary>Vacuum tube (issue #420, hyperloop-style): pods in a low-pressure tube at 700-1000 km/h, very wide curves, on pylons or in tunnel.</summary>
        VacuumTube,
    }

    /// <summary>How a line is electrified. Append only: part of the save format.</summary>
    public enum Electrification : byte
    {
        /// <summary>No power supply: diesel, hydrogen and battery trains only.</summary>
        None,
        /// <summary>Overhead contact wire (catenary) on masts.</summary>
        Overhead,
        /// <summary>A conductor rail beside the running rails: the formation is fenced, no level crossings.</summary>
        ThirdRail,
    }

    /// <summary>Which way trains run on a track, looking from a segment's start to its end.</summary>
    public enum TrackDirection : byte
    {
        Forward,
        Backward,
        /// <summary>Either way: single lines and reversible middle tracks.</summary>
        Both,
    }

    /// <summary>What a track is for on a multi-track line.</summary>
    public enum TrackRole : byte
    {
        /// <summary>The only track each way.</summary>
        Main,
        /// <summary>The fast pair of a four-track line (inner tracks).</summary>
        Fast,
        /// <summary>The slow pair of a four-track line (outer tracks, serving stations).</summary>
        Slow,
        /// <summary>The middle track of a three-track line, worked in the peak direction or for overtaking.</summary>
        Reversible,
    }

    /// <summary>One strip across a railway formation. Append only: part of the save format.</summary>
    public enum RailStripType : byte
    {
        /// <summary>A track; the track centre is the middle of the strip, so adjacent centres are a strip width apart.</summary>
        Track,
        /// <summary>Ballast shoulder and walkway (cess) at the edge of the formation; masts stand here when overhead wire is on the outside.</summary>
        Cess,
        /// <summary>Extra space between two pairs of tracks, for catenary masts.</summary>
        Interspace,
    }

    /// <summary>
    /// A traction power supply: voltage, and frequency for AC (0 for DC).
    /// Written "25kV 50Hz AC", "15kV 16.7Hz AC", "3kV DC", "1.5kV DC",
    /// "750V DC", as OpenStreetMap's voltage and frequency tags give them.
    /// </summary>
    [Serializable]
    public struct PowerSystem : IEquatable<PowerSystem>
    {
        public int Volts;

        /// <summary>Frequency in hundredths of a hertz (5000 = 50 Hz, 1670 = 16.7 Hz); 0 for DC.</summary>
        public int FrequencyCentiHz;

        public PowerSystem(int volts, int frequencyCentiHz)
        {
            Volts = volts;
            FrequencyCentiHz = frequencyCentiHz;
        }

        /// <summary>25 kV 50 Hz: high-speed lines everywhere, main lines in France (north), Portugal, the UK, Denmark, Finland, Hungary...</summary>
        public static readonly PowerSystem Ac25kV50Hz = new PowerSystem(25_000, 5000);
        /// <summary>15 kV 16.7 Hz: Germany, Austria, Switzerland, Sweden, Norway.</summary>
        public static readonly PowerSystem Ac15kV16Hz7 = new PowerSystem(15_000, 1670);
        /// <summary>3 kV DC: Italy, Belgium, Poland, Spain (conventional), Czechia (north).</summary>
        public static readonly PowerSystem Dc3kV = new PowerSystem(3_000, 0);
        /// <summary>1.5 kV DC: the Netherlands, southern France, Lisbon's Cascais line, many metros and light rail.</summary>
        public static readonly PowerSystem Dc1500V = new PowerSystem(1_500, 0);
        /// <summary>750 V DC: third rail (southern England, metros) and tram and light-rail wire.</summary>
        public static readonly PowerSystem Dc750V = new PowerSystem(750, 0);

        public bool IsNone => Volts == 0;

        public bool Ac => FrequencyCentiHz > 0;

        /// <summary>
        /// Reads "25kV 50Hz", "15 kV 16.7 Hz AC", "25kV AC" (50 Hz; 15 kV AC
        /// means 16.7 Hz), "1.5kV DC", "750V DC", or volts alone ("3000" is DC, "25000" is 50 Hz AC).
        /// Case and spaces do not matter.
        /// </summary>
        public static bool TryParse(string text, out PowerSystem system)
        {
            system = default;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string s = text.Replace(" ", string.Empty).ToUpperInvariant();
            bool? ac = null;
            if (s.EndsWith("AC", StringComparison.Ordinal))
            {
                ac = true;
                s = s.Substring(0, s.Length - 2);
            }
            else if (s.EndsWith("DC", StringComparison.Ordinal))
            {
                ac = false;
                s = s.Substring(0, s.Length - 2);
            }

            double hz = -1;
            if (s.EndsWith("HZ", StringComparison.Ordinal))
            {
                int v = s.LastIndexOf('V');
                if (v < 0 || !double.TryParse(s.Substring(v + 1, s.Length - v - 3), NumberStyles.Float, CultureInfo.InvariantCulture, out hz) || hz < 0 || hz > 100)
                {
                    return false;
                }

                s = s.Substring(0, v + 1);
                if (ac == false && hz > 0)
                {
                    return false;
                }

                ac = hz > 0;
            }

            double scale = 1;
            if (s.EndsWith("KV", StringComparison.Ordinal))
            {
                scale = 1000;
                s = s.Substring(0, s.Length - 2);
            }
            else if (s.EndsWith("V", StringComparison.Ordinal))
            {
                s = s.Substring(0, s.Length - 1);
            }
            else if (ac != null)
            {
                return false;
            }

            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double volts) || volts <= 0 || volts * scale > 50_000)
            {
                return false;
            }

            int whole = (int)Math.Round(volts * scale);
            ac ??= whole >= 10_000;   // a bare voltage: high ones are AC, as everywhere in Europe
            if (ac != true)
            {
                system = new PowerSystem(whole, 0);
                return true;
            }

            if (hz < 0)
            {
                hz = whole == 15_000 ? 16.7 : 50;
            }

            system = new PowerSystem(whole, (int)Math.Round(hz * 100));
            return true;
        }

        public bool Equals(PowerSystem other) => Volts == other.Volts && FrequencyCentiHz == other.FrequencyCentiHz;

        public override bool Equals(object obj) => obj is PowerSystem other && Equals(other);

        public override int GetHashCode() => Volts * 7919 + FrequencyCentiHz;

        public static bool operator ==(PowerSystem a, PowerSystem b) => a.Equals(b);

        public static bool operator !=(PowerSystem a, PowerSystem b) => !a.Equals(b);

        string VoltsText => Volts >= 1000
            ? (Volts / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + "kV"
            : Volts.ToString(CultureInfo.InvariantCulture) + "V";

        string HertzText => (FrequencyCentiHz / 100.0).ToString("0.##", CultureInfo.InvariantCulture) + "Hz";

        /// <summary>The system's part of a preset id: "25kv-50hz", "15kv-16.7hz", "3kv-dc", "750v-dc".</summary>
        public string IdPart => IsNone ? "none" : (VoltsText + "-" + (Ac ? HertzText : "DC")).ToLowerInvariant();

        public override string ToString() => IsNone ? "none" : Ac ? $"{VoltsText} {HertzText} AC" : $"{VoltsText} DC";
    }

    public static class RailKindExtensions
    {
        /// <summary>The kind's word in ids, the ruleset and the console: "light_rail", "metro", "commuter", "heavy", "high_speed".</summary>
        public static string Key(this RailKind kind) => kind switch
        {
            RailKind.LightRail => "light_rail",
            RailKind.Metro => "metro",
            RailKind.Commuter => "commuter",
            RailKind.Heavy => "heavy",
            RailKind.HighSpeed => "high_speed",
            RailKind.Rack => "rack",
            RailKind.Maglev => "maglev",
            RailKind.VacuumTube => "vacuum_tube",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        /// <summary>The kind's part of a preset id: "light-rail", "high-speed".</summary>
        public static string IdPart(this RailKind kind) => kind.Key().Replace('_', '-');

        /// <summary>Reads a kind from its key, its id part or a short word ("light", "hs", "highspeed").</summary>
        public static bool TryParse(string word, out RailKind kind)
        {
            switch ((word ?? string.Empty).Trim().ToLowerInvariant().Replace("-", "_"))
            {
                case "light_rail": case "light": case "lightrail": case "lrt": kind = RailKind.LightRail; return true;
                case "metro": case "subway": case "underground": kind = RailKind.Metro; return true;
                case "commuter": case "suburban": case "regional": kind = RailKind.Commuter; return true;
                case "heavy": case "main": case "mainline": case "heavy_rail": kind = RailKind.Heavy; return true;
                case "high_speed": case "highspeed": case "hs": case "hsr": kind = RailKind.HighSpeed; return true;
                case "rack": case "cog": case "rack_railway": case "cog_railway": kind = RailKind.Rack; return true;
                case "maglev": kind = RailKind.Maglev; return true;
                case "vacuum_tube": case "vacuumtube": case "hyperloop": kind = RailKind.VacuumTube; return true;
                default: kind = default; return false;
            }
        }

        /// <summary>Heavy rail in the broad sense (commuter, main line, high speed): state owned in the default rules, left-hand running by default.</summary>
        public static bool IsMainLine(this RailKind kind) => kind == RailKind.Commuter || kind == RailKind.Heavy || kind == RailKind.HighSpeed;
    }

    public static class ElectrificationExtensions
    {
        /// <summary>The word in ids and the console: "none", "overhead", "third-rail".</summary>
        public static string IdPart(this Electrification e) => e switch
        {
            Electrification.None => "none",
            Electrification.Overhead => "overhead",
            Electrification.ThirdRail => "third-rail",
            _ => throw new ArgumentOutOfRangeException(nameof(e)),
        };

        public static bool TryParse(string word, out Electrification e)
        {
            switch ((word ?? string.Empty).Trim().ToLowerInvariant().Replace("_", "-"))
            {
                case "none": case "diesel": case "off": case "no": e = Electrification.None; return true;
                case "overhead": case "catenary": case "ocs": case "wire": case "wires": e = Electrification.Overhead; return true;
                case "third-rail": case "thirdrail": case "third": case "3rd": case "conductor": e = Electrification.ThirdRail; return true;
                default: e = default; return false;
            }
        }
    }
}
