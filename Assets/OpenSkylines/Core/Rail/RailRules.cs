using System;
using System.Collections.Generic;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.Rail
{
    /// <summary>
    /// The engineering standard of one kind of railway: gauge, speed, track
    /// spacing, formation width, grade and curve limits, clearances, power
    /// systems and costs. Lengths in metres, speeds in metres per second.
    /// </summary>
    public sealed class RailKindRules
    {
        /// <summary>The gauge this kind is built to unless a preset says otherwise, in millimetres: 1435 standard, 1668 Iberian, 1000 metre gauge.</summary>
        public int GaugeMm = RailRules.StandardGaugeMm;

        /// <summary>Line speed the presets are built for, in m/s.</summary>
        public float DesignSpeed;

        /// <summary>Distance between the centres of two adjacent tracks.</summary>
        public float TrackSpacing;

        /// <summary>Ballast shoulder and walkway beyond half a track spacing, from the outer track to the formation edge.</summary>
        public float CessWidth;

        /// <summary>Extra cess for catenary masts on the outside of the formation.</summary>
        public float MastWidth = 0.6f;

        /// <summary>Extra space between the two pairs of a four-track line for masts there.</summary>
        public float Interspace = 1.5f;

        /// <summary>Steepest ruling grade (0.025 = 2.5 %).</summary>
        public float MaxGrade;

        /// <summary>Tightest curve whatever the speed (switches, depots, slow sections).</summary>
        public float AbsoluteMinRadius;

        /// <summary>Most cant (superelevation) in millimetres, and the most cant deficiency allowed; together they set the curve radius for a speed.</summary>
        public int MaxCantMm = 150;
        public int MaxCantDeficiencyMm = 100;

        /// <summary>Height above the rails a bridge or tunnel must leave without electrification (the structure gauge).</summary>
        public float Clearance;

        /// <summary>Height above the rails with overhead wire (contact wire, its support and electrical clearance).</summary>
        public float OverheadClearance;

        /// <summary>Nominal contact wire height above the rails.</summary>
        public float ContactWireHeight = 5.5f;

        /// <summary>
        /// The power systems this kind's presets come in, for overhead wire and
        /// for third rail; the first of each is the kind's own (what the
        /// ruleset's country uses). Every network differs, so the presets
        /// offer each one.
        /// </summary>
        public PowerSystem[] OverheadSystems = { PowerSystem.Ac25kV50Hz };
        public PowerSystem[] ThirdRailSystems = { PowerSystem.Dc750V };

        /// <summary>The other gauges this kind's presets come in besides its own, or null for every gauge the rules name.</summary>
        public int[] OtherGauges;

        public PowerSystem OverheadSystem => OverheadSystems.Length > 0 ? OverheadSystems[0] : default;
        public PowerSystem ThirdRailSystem => ThirdRailSystems.Length > 0 ? ThirdRailSystems[0] : default;

        /// <summary>The systems offered for an electrification (none for <see cref="Electrification.None"/>).</summary>
        public PowerSystem[] SystemsFor(Electrification e) => e switch
        {
            Electrification.Overhead => OverheadSystems,
            Electrification.ThirdRail => ThirdRailSystems,
            _ => new[] { default(PowerSystem) },
        };

        /// <summary>Building cost of one metre of one track (formation, ballast, sleepers, rails), and of electrifying it, in cents.</summary>
        public long CostPerTrackMetreCents;
        public long OverheadPerTrackMetreCents;
        public long ThirdRailPerTrackMetreCents;

        /// <summary>Running cost of one kilometre of one track a year, in cents; electrified track costs this much more again in basis points.</summary>
        public long UpkeepPerTrackKmCents;
        public int ElectrifiedUpkeepPremiumBp = 2_000;

        public RailKindRules Clone()
        {
            var copy = (RailKindRules)MemberwiseClone();
            copy.OverheadSystems = (PowerSystem[])OverheadSystems.Clone();
            copy.ThirdRailSystems = (PowerSystem[])ThirdRailSystems.Clone();
            copy.OtherGauges = (int[])OtherGauges?.Clone();
            return copy;
        }
    }

    /// <summary>
    /// Ownership and engineering rules of railways. Read from the ruleset's
    /// <c>rail</c> table and the <c>rail</c> part of its <c>networks</c> table
    /// when a ruleset is activated (see docs/RULESETS.md); <see cref="Default"/>
    /// applies until then.
    /// </summary>
    public sealed class RailRules
    {
        static RailRules s_Current;

        /// <summary>The rules of the game in progress; <see cref="Default"/> until a ruleset sets them.</summary>
        public static RailRules Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        readonly Dictionary<RailKind, RailKindRules> m_Kinds = new Dictionary<RailKind, RailKindRules>();
        readonly Dictionary<RailKind, TransportOwner> m_Owners = new Dictionary<RailKind, TransportOwner>();

        /// <summary>Above this speed third rail is not allowed (shoe gear and gaps limit it), in m/s.</summary>
        public float ThirdRailMaxSpeed = 160f / 3.6f;

        public const int StandardGaugeMm = 1435;
        public const int IberianGaugeMm = 1668;
        public const int MetreGaugeMm = 1000;

        /// <summary>Narrow-gauge track (below standard): slower and with tighter curves, in m/s and metres.</summary>
        public float NarrowGaugeMaxSpeed = 100f / 3.6f;
        public float NarrowGaugeMinRadius = 60f;

        /// <summary>The gauges a kind's presets come in: its own first, then the others it allows.</summary>
        public List<int> GaugesOf(RailKind kind)
        {
            RailKindRules k = Kind(kind);
            var list = new List<int> { k.GaugeMm };
            if (k.OtherGauges != null)
            {
                foreach (int g in k.OtherGauges)
                {
                    if (!list.Contains(g))
                    {
                        list.Add(g);
                    }
                }
            }
            else
            {
                foreach ((_, int g) in m_Gauges)
                {
                    if (!list.Contains(g))
                    {
                        list.Add(g);
                    }
                }
            }

            return list;
        }

        readonly List<(string name, int mm)> m_Gauges = new List<(string, int)>();
        readonly List<(int first, int second)> m_DualGauges = new List<(int, int)>();

        /// <summary>The gauges presets are offered in, by name ("standard", "iberian"), in order.</summary>
        public IReadOnlyList<(string name, int mm)> Gauges => m_Gauges;

        /// <summary>Pairs of gauges that can share a track (three rails), first the main one.</summary>
        public IReadOnlyList<(int first, int second)> DualGauges => m_DualGauges;

        /// <summary>How much more a dual-gauge track costs to build and keep, in basis points of the track (15 000 = 150 % more): a third rail, special sleepers, and switches and crossings that are made one by one.</summary>
        public int DualGaugePremiumBp = 15_000;

        /// <summary>Dual-gauge track is slower: its switches and the offset rail limit speed, in m/s.</summary>
        public float DualGaugeMaxSpeed = 160f / 3.6f;

        public void SetGauges(IEnumerable<(string name, int mm)> gauges)
        {
            m_Gauges.Clear();
            m_Gauges.AddRange(gauges);
        }

        public void SetDualGauges(IEnumerable<(int first, int second)> pairs)
        {
            m_DualGauges.Clear();
            m_DualGauges.AddRange(pairs);
        }

        /// <summary>A gauge's name in ids and the console ("standard", "iberian"), or its width ("1000mm") when the rules do not name it.</summary>
        public string GaugeName(int mm)
        {
            foreach ((string name, int g) in m_Gauges)
            {
                if (g == mm)
                {
                    return name;
                }
            }

            return mm.ToString(System.Globalization.CultureInfo.InvariantCulture) + "mm";
        }

        /// <summary>Reads a gauge by name or as millimetres ("iberian", "1668", "1668mm").</summary>
        public bool TryParseGauge(string word, out int mm)
        {
            string w = (word ?? string.Empty).Trim().ToLowerInvariant();
            foreach ((string name, int g) in m_Gauges)
            {
                if (name == w)
                {
                    mm = g;
                    return true;
                }
            }

            if (w.EndsWith("mm", StringComparison.Ordinal))
            {
                w = w.Substring(0, w.Length - 2);
            }

            return int.TryParse(w, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out mm) && mm >= 600 && mm <= 1700;
        }

        public RailKindRules Kind(RailKind kind) => m_Kinds.TryGetValue(kind, out RailKindRules r) ? r : throw new ArgumentOutOfRangeException(nameof(kind));

        public void SetKind(RailKind kind, RailKindRules rules) => m_Kinds[kind] = rules ?? throw new ArgumentNullException(nameof(rules));

        /// <summary>Who builds and owns a kind of line: main lines are the state's in the default rules, the rest the municipality's.</summary>
        public TransportOwner OwnerOf(RailKind kind) =>
            Politics.NationalAssets.TryRail(kind, out TransportOwner traded) ? traded // god mode bought or sold it (issue #330)
            : m_Owners.TryGetValue(kind, out TransportOwner o) ? o : TransportOwner.Municipal;

        public void SetOwner(RailKind kind, TransportOwner owner) => m_Owners[kind] = owner;

        /// <summary>The ruleset's network and part for a kind, as in its <c>networks</c> table: ("rail", "heavy").</summary>
        public static (string network, string part) RulesetPart(RailKind kind) => ("rail", kind.Key());

        /// <summary>The running side trains of a kind keep to in a game set up with these sides.</summary>
        public static TrafficSide SideOf(RailKind kind, TrafficSides sides) => kind switch
        {
            RailKind.LightRail => sides.LightRail,
            RailKind.Metro => sides.Metro,
            _ => sides.HeavyRail,
        };

        /// <summary>
        /// Tightest curve for a speed: R = 11.8 V² / (cant + cant deficiency),
        /// V in km/h and cant in mm (the usual railway formula), and never less
        /// than the kind's absolute minimum.
        /// </summary>
        public float MinCurveRadius(RailKind kind, float speed, int gaugeMm = 0)
        {
            RailKindRules k = Kind(kind);
            float kmh = speed * 3.6f;
            int allowance = Math.Max(1, k.MaxCantMm + k.MaxCantDeficiencyMm);
            float floor = gaugeMm > 0 && gaugeMm < StandardGaugeMm ? Math.Min(k.AbsoluteMinRadius, NarrowGaugeMinRadius) : k.AbsoluteMinRadius;
            return Math.Max(floor, 11.8f * kmh * kmh / allowance);
        }

        /// <summary>Fastest speed through a curve of this radius, in m/s, before the kind's design speed caps it.</summary>
        public float CurveSpeed(RailKind kind, float radius)
        {
            RailKindRules k = Kind(kind);
            int allowance = Math.Max(1, k.MaxCantMm + k.MaxCantDeficiencyMm);
            float kmh = (float)Math.Sqrt(Math.Max(0f, radius) * allowance / 11.8f);
            return kmh / 3.6f;
        }

        /// <summary>The power system a kind uses by default with an electrification, or none.</summary>
        public PowerSystem PowerOf(RailKind kind, Electrification e) => e switch
        {
            Electrification.Overhead => Kind(kind).OverheadSystem,
            Electrification.ThirdRail => Kind(kind).ThirdRailSystem,
            _ => default,
        };

        /// <summary>
        /// True when a train can run on a track: its gauge is the track's (or
        /// the second gauge of dual-gauge track), and an electric train needs
        /// the power system it was built for (dual-system trains pass each
        /// they carry). Trains without <paramref name="trainSystems"/> (diesel,
        /// battery, hydrogen) run on any track of their gauge.
        /// </summary>
        public static bool CanRun(int trainGaugeMm, IReadOnlyCollection<PowerSystem> trainSystems, int trackGaugeMm, int trackSecondGaugeMm, PowerSystem trackSystem)
        {
            if (trainGaugeMm <= 0 || (trainGaugeMm != trackGaugeMm && trainGaugeMm != trackSecondGaugeMm))
            {
                return false;
            }

            if (trainSystems == null || trainSystems.Count == 0)
            {
                return true;
            }

            if (trackSystem.IsNone)
            {
                return false;
            }

            foreach (PowerSystem s in trainSystems)
            {
                if (s == trackSystem)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Building cost of a section per metre of route, in cents: each track
        /// (dual gauge at its premium), plus its electrification.
        /// </summary>
        public long CostPerMetreCents(RailCrossSection section)
        {
            RailKindRules k = Kind(section.Kind);
            long track = k.CostPerTrackMetreCents;
            if (section.IsDualGauge)
            {
                track += track * DualGaugePremiumBp / 10_000;
            }

            long perTrack = track + section.Electrification switch
            {
                Electrification.Overhead => k.OverheadPerTrackMetreCents,
                Electrification.ThirdRail => k.ThirdRailPerTrackMetreCents,
                _ => 0,
            };
            return perTrack * section.TrackCount;
        }

        /// <summary>Running cost of a section per kilometre of route and year, in cents.</summary>
        public long UpkeepPerKmCents(RailCrossSection section)
        {
            RailKindRules k = Kind(section.Kind);
            long perTrack = k.UpkeepPerTrackKmCents;
            if (section.IsDualGauge)
            {
                perTrack += perTrack * DualGaugePremiumBp / 10_000;
            }

            if (section.Electrification != Electrification.None)
            {
                perTrack += k.UpkeepPerTrackKmCents * k.ElectrifiedUpkeepPremiumBp / 10_000;
            }

            return perTrack * section.TrackCount;
        }

        public RailRules Clone()
        {
            var copy = new RailRules { ThirdRailMaxSpeed = ThirdRailMaxSpeed, DualGaugePremiumBp = DualGaugePremiumBp, DualGaugeMaxSpeed = DualGaugeMaxSpeed, NarrowGaugeMaxSpeed = NarrowGaugeMaxSpeed, NarrowGaugeMinRadius = NarrowGaugeMinRadius };
            copy.m_Gauges.AddRange(m_Gauges);
            copy.m_DualGauges.AddRange(m_DualGauges);
            foreach (KeyValuePair<RailKind, RailKindRules> pair in m_Kinds)
            {
                copy.m_Kinds[pair.Key] = pair.Value.Clone();
            }

            foreach (KeyValuePair<RailKind, TransportOwner> pair in m_Owners)
            {
                copy.m_Owners[pair.Key] = pair.Value;
            }

            return copy;
        }

        const float Kmh = 1f / 3.6f;

        /// <summary>
        /// European standards (EN 15273 gauges, TSI infrastructure). Every kind
        /// is built to standard gauge by default; Iberian gauge, dual
        /// standard/Iberian gauge and metre gauge (light rail, commuter and
        /// main lines only: narrow-gauge lines, mostly unelectrified, such as
        /// Portugal's Linha do Vouga) are offered as presets (country rulesets
        /// change the defaults: core.rules-portugal builds main lines Iberian); main lines are the state's and light rail
        /// and metro the municipality's. Prices are typical of Western Europe
        /// in 2024, per metre of one track: €3 500 light rail, €3 000 metro on
        /// the surface (tunnels cost extra), €2 500 commuter, €3 000 main line,
        /// €6 000 high speed (earthworks and structures for gentle curves).
        /// </summary>
        public static RailRules Default()
        {
            var r = new RailRules();
            r.SetGauges(new[] { ("metre", MetreGaugeMm), ("standard", StandardGaugeMm), ("iberian", IberianGaugeMm) });
            r.SetDualGauges(new[] { (IberianGaugeMm, StandardGaugeMm) });
            r.SetKind(RailKind.LightRail, new RailKindRules
            {
                DesignSpeed = 80f * Kmh, TrackSpacing = 3.4f, CessWidth = 0.8f, MastWidth = 0.4f, Interspace = 1.0f,
                MaxGrade = 0.06f, AbsoluteMinRadius = 25f, MaxCantMm = 100, MaxCantDeficiencyMm = 100,
                Clearance = 4.0f, OverheadClearance = 5.6f, ContactWireHeight = 5.0f,
                OverheadSystems = new[] { PowerSystem.Dc750V, PowerSystem.Dc1500V }, ThirdRailSystems = new[] { PowerSystem.Dc750V },
                CostPerTrackMetreCents = 350_000, OverheadPerTrackMetreCents = 60_000, ThirdRailPerTrackMetreCents = 50_000,
                UpkeepPerTrackKmCents = 4_000_000,
            });
            r.SetKind(RailKind.Metro, new RailKindRules
            {
                DesignSpeed = 90f * Kmh, TrackSpacing = 3.5f, CessWidth = 0.75f, MastWidth = 0.4f, Interspace = 1.0f,
                MaxGrade = 0.04f, AbsoluteMinRadius = 120f, MaxCantMm = 120, MaxCantDeficiencyMm = 100,
                Clearance = 3.9f, OverheadClearance = 4.6f, ContactWireHeight = 4.3f,
                OverheadSystems = new[] { PowerSystem.Dc1500V, PowerSystem.Dc750V }, ThirdRailSystems = new[] { PowerSystem.Dc750V, PowerSystem.Dc1500V },
                CostPerTrackMetreCents = 300_000, OverheadPerTrackMetreCents = 50_000, ThirdRailPerTrackMetreCents = 40_000,
                UpkeepPerTrackKmCents = 5_000_000,
                OtherGauges = new[] { IberianGaugeMm },
            });
            r.SetKind(RailKind.Commuter, new RailKindRules
            {
                DesignSpeed = 120f * Kmh, TrackSpacing = 4.0f, CessWidth = 1.5f, Interspace = 1.5f,
                MaxGrade = 0.025f, AbsoluteMinRadius = 190f, MaxCantMm = 160, MaxCantDeficiencyMm = 130,
                Clearance = 4.8f, OverheadClearance = 6.0f, ContactWireHeight = 5.5f,
                OverheadSystems = new[] { PowerSystem.Ac25kV50Hz, PowerSystem.Ac15kV16Hz7, PowerSystem.Dc3kV, PowerSystem.Dc1500V }, ThirdRailSystems = new[] { PowerSystem.Dc750V },
                CostPerTrackMetreCents = 250_000, OverheadPerTrackMetreCents = 70_000, ThirdRailPerTrackMetreCents = 50_000,
                UpkeepPerTrackKmCents = 3_000_000,
            });
            r.SetKind(RailKind.Heavy, new RailKindRules
            {
                DesignSpeed = 160f * Kmh, TrackSpacing = 4.0f, CessWidth = 1.75f, Interspace = 1.5f,
                MaxGrade = 0.0125f, AbsoluteMinRadius = 190f, MaxCantMm = 160, MaxCantDeficiencyMm = 130,
                Clearance = 4.8f, OverheadClearance = 6.0f, ContactWireHeight = 5.5f,
                OverheadSystems = new[] { PowerSystem.Ac25kV50Hz, PowerSystem.Ac15kV16Hz7, PowerSystem.Dc3kV, PowerSystem.Dc1500V }, ThirdRailSystems = new[] { PowerSystem.Dc750V },
                CostPerTrackMetreCents = 300_000, OverheadPerTrackMetreCents = 70_000, ThirdRailPerTrackMetreCents = 50_000,
                UpkeepPerTrackKmCents = 3_500_000,
            });
            r.SetKind(RailKind.HighSpeed, new RailKindRules
            {
                DesignSpeed = 300f * Kmh, TrackSpacing = 4.5f, CessWidth = 2.25f, Interspace = 1.5f,
                MaxGrade = 0.035f, AbsoluteMinRadius = 1500f, MaxCantMm = 180, MaxCantDeficiencyMm = 100,
                Clearance = 4.8f, OverheadClearance = 6.2f, ContactWireHeight = 5.3f,
                OverheadSystems = new[] { PowerSystem.Ac25kV50Hz, PowerSystem.Ac15kV16Hz7 }, ThirdRailSystems = new[] { PowerSystem.Dc750V },
                CostPerTrackMetreCents = 600_000, OverheadPerTrackMetreCents = 90_000, ThirdRailPerTrackMetreCents = 50_000,
                UpkeepPerTrackKmCents = 6_000_000,
                OtherGauges = new[] { IberianGaugeMm },
            });

            r.SetOwner(RailKind.LightRail, TransportOwner.Municipal);
            r.SetOwner(RailKind.Metro, TransportOwner.Municipal);
            r.SetOwner(RailKind.Commuter, TransportOwner.State);
            r.SetOwner(RailKind.Heavy, TransportOwner.State);
            r.SetOwner(RailKind.HighSpeed, TransportOwner.State);
            return r;
        }
    }
}
