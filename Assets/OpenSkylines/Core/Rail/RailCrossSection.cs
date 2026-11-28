using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenSkylines.Core.Rail
{
    /// <summary>One strip across a railway formation, in real metres. Part of the save format.</summary>
    [Serializable]
    public struct RailStrip : IEquatable<RailStrip>
    {
        public RailStripType Type;
        public float Width;

        /// <summary>Tracks only: which way trains run and what the track is for.</summary>
        public TrackDirection Direction;
        public TrackRole Role;

        /// <summary>Tracks only: gauge in millimetres.</summary>
        public int GaugeMm;

        /// <summary>Tracks only: the second gauge of a dual-gauge track (a third running rail), or 0.</summary>
        public int SecondGaugeMm;

        public RailStrip(RailStripType type, float width, TrackDirection direction = TrackDirection.Both, TrackRole role = TrackRole.Main, int gaugeMm = 0, int secondGaugeMm = 0)
        {
            Type = type;
            Width = width;
            Direction = direction;
            Role = role;
            GaugeMm = gaugeMm;
            SecondGaugeMm = secondGaugeMm;
        }

        /// <summary>True when a train of this gauge can run on the track.</summary>
        public bool Carries(int gaugeMm) => IsTrack && gaugeMm > 0 && (gaugeMm == GaugeMm || gaugeMm == SecondGaugeMm);

        public bool IsTrack => Type == RailStripType.Track;

        public bool Equals(RailStrip o) =>
            Type == o.Type && Width.Equals(o.Width) && Direction == o.Direction && Role == o.Role && GaugeMm == o.GaugeMm && SecondGaugeMm == o.SecondGaugeMm;

        public override bool Equals(object obj) => obj is RailStrip o && Equals(o);

        public override int GetHashCode() => HashCode.Combine((int)Type, Width, (int)Direction, (int)Role, GaugeMm, SecondGaugeMm);

        public override string ToString() =>
            IsTrack
                ? FormattableString.Invariant($"Track {Direction} {Role} {Width:0.##} m {GaugeMm}{(SecondGaugeMm > 0 ? "+" + SecondGaugeMm : string.Empty)} mm")
                : FormattableString.Invariant($"{Type} {Width:0.##} m");
    }

    /// <summary>
    /// A railway's cross-section: every strip of the formation from the left
    /// edge to the right, looking from a segment's start to its end, like a
    /// road's CrossSection. Built for right-hand running and mirrored for
    /// left-hand running. Presets are cross-sections.
    /// </summary>
    [Serializable]
    public sealed class RailCrossSection
    {
        /// <summary>Preset id this was made from, such as "core.rail.heavy-double-overhead".</summary>
        public string Id;

        /// <summary>Name shown in tooltips (translated through Translations.T by the UI).</summary>
        public string Name;

        public RailKind Kind;
        public Electrification Electrification;

        /// <summary>The traction power of the line; none without electrification.</summary>
        public PowerSystem Power;

        /// <summary>Line speed in metres per second.</summary>
        public float SpeedLimit;

        /// <summary>Height above the rails bridges and tunnels must leave over this line.</summary>
        public float Clearance;

        public readonly List<RailStrip> Strips = new List<RailStrip>();

        /// <summary>Rack track (issue #427): the rack system's key (<see cref="RackSystemRules.Key"/>); null for anything else.</summary>
        public string RackSystem;

        public RailCrossSection()
        {
        }

        public RailCrossSection(string id, string name, RailKind kind, Electrification electrification, PowerSystem power, float speedLimit, float clearance, IEnumerable<RailStrip> strips)
        {
            Id = id;
            Name = name;
            Kind = kind;
            Electrification = electrification;
            Power = power;
            SpeedLimit = speedLimit;
            Clearance = clearance;
            Strips.AddRange(strips);
        }

        public RailCrossSection Clone() => new RailCrossSection(Id, Name, Kind, Electrification, Power, SpeedLimit, Clearance, Strips) { RackSystem = RackSystem };

        /// <summary>Width of the formation, cess to cess, in metres.</summary>
        public float TotalWidth
        {
            get
            {
                float w = 0f;
                foreach (RailStrip s in Strips)
                {
                    w += s.Width;
                }

                return w;
            }
        }

        public int TrackCount
        {
            get
            {
                int n = 0;
                foreach (RailStrip s in Strips)
                {
                    if (s.IsTrack)
                    {
                        n++;
                    }
                }

                return n;
            }
        }

        /// <summary>The gauge of the tracks (of the first track if they differ).</summary>
        public int GaugeMm
        {
            get
            {
                foreach (RailStrip s in Strips)
                {
                    if (s.IsTrack)
                    {
                        return s.GaugeMm;
                    }
                }

                return 0;
            }
        }

        /// <summary>The second gauge of dual-gauge track, or 0.</summary>
        public int SecondGaugeMm
        {
            get
            {
                foreach (RailStrip s in Strips)
                {
                    if (s.IsTrack)
                    {
                        return s.SecondGaugeMm;
                    }
                }

                return 0;
            }
        }

        public bool IsDualGauge => SecondGaugeMm > 0;

        /// <summary>Third rail formations are fenced along their whole length and cannot cross roads on the level.</summary>
        public bool Fenced => Electrification == Electrification.ThirdRail;

        /// <summary>Never with third rail, nor where the kind's rules forbid it (<see cref="RailKindRules.LevelCrossings"/>: metro, high speed, maglev, vacuum tube).</summary>
        public bool AllowsLevelCrossings => Electrification != Electrification.ThirdRail && RailRules.Current.LevelCrossings(Kind);

        /// <summary>Offset of each track centre from the formation's centre line, left to right (negative is left).</summary>
        public List<float> TrackOffsets()
        {
            var offsets = new List<float>();
            float x = -TotalWidth / 2f;
            foreach (RailStrip s in Strips)
            {
                if (s.IsTrack)
                {
                    offsets.Add(x + s.Width / 2f);
                }

                x += s.Width;
            }

            return offsets;
        }

        /// <summary>The same formation for the other running side: strips in reverse order, so forward trains keep to the left.</summary>
        public RailCrossSection Mirrored()
        {
            RailCrossSection m = Clone();
            m.Strips.Reverse();
            return m;
        }

        /// <summary>What is wrong with this section, if anything.</summary>
        public List<string> Validate(RailRules rules = null)
        {
            var problems = new List<string>();
            if (TrackCount == 0)
            {
                problems.Add("a railway needs at least one track");
            }

            foreach (RailStrip s in Strips)
            {
                if (!(s.Width > 0f) || s.Width > 20f)
                {
                    problems.Add(FormattableString.Invariant($"{s.Type} width {s.Width} m is not between 0 and 20 m"));
                }

                if (s.IsTrack && (s.GaugeMm < 600 || s.GaugeMm > 1700))
                {
                    problems.Add(FormattableString.Invariant($"gauge {s.GaugeMm} mm is not between 600 and 1700 mm"));
                }

                if (s.IsTrack && s.SecondGaugeMm != 0 && (s.SecondGaugeMm < 600 || s.SecondGaugeMm > 1700 || s.SecondGaugeMm == s.GaugeMm))
                {
                    problems.Add(FormattableString.Invariant($"second gauge {s.SecondGaugeMm} mm must be another gauge between 600 and 1700 mm"));
                }
            }

            if (Electrification == Electrification.None != Power.IsNone)
            {
                problems.Add("the power system must be set exactly when the line is electrified");
            }

            if (!(SpeedLimit > 0f))
            {
                problems.Add("a railway needs a speed limit");
            }

            if (rules != null && Electrification == Electrification.ThirdRail && SpeedLimit > rules.ThirdRailMaxSpeed + 0.01f)
            {
                problems.Add(FormattableString.Invariant($"third rail allows at most {rules.ThirdRailMaxSpeed * 3.6f:0} km/h"));
            }

            return problems;
        }

        /// <summary>A compact picture of the strips, left to right: "c|=|i|=|c" with ← → ↔ for tracks.</summary>
        public override string ToString()
        {
            var sb = new StringBuilder();
            foreach (RailStrip s in Strips)
            {
                if (sb.Length > 0)
                {
                    sb.Append(' ');
                }

                sb.Append(s.Type switch
                {
                    RailStripType.Track => s.Direction switch
                    {
                        TrackDirection.Forward => "↑",
                        TrackDirection.Backward => "↓",
                        _ => "↕",
                    } + (s.Role == TrackRole.Fast ? "F" : s.Role == TrackRole.Slow ? "S" : string.Empty),
                    RailStripType.Cess => "c",
                    _ => "|",
                });
                sb.Append(s.Width.ToString("0.##", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }
    }
}
