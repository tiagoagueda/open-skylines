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

        /// <summary>
        /// The electrifications this kind's presets come in, or null for all
        /// three (third rail still only up to <see cref="RailRules.ThirdRailMaxSpeed"/>).
        /// A maglev guideway or a vacuum tube is offered unelectrified only:
        /// it powers its trains itself (<see cref="PoweredGuideway"/>).
        /// </summary>
        public Electrification[] Electrifications;

        /// <summary>The guideway itself drives the trains (a maglev's long stator, a tube's linear motors): no wire or third rail is needed or checked.</summary>
        public bool PoweredGuideway;

        /// <summary>Whether its track may cross a road on the level (never with third rail; never on metro, high-speed, maglev or tube lines).</summary>
        public bool LevelCrossings = true;

        /// <summary>Most tracks side by side its presets come with (1 to 4).</summary>
        public int MaxTracks = 4;

        /// <summary>
        /// Other kinds of track this kind's trains also run on when gauge and
        /// power fit, or null: rack trains run on the adhesion track of light
        /// rail and commuter lines between their rack sections (a mixed line,
        /// issue #427). The main-line kinds' rules (high speed on main lines)
        /// are <see cref="OpenSkylines.Core.Transit.TrainRoutes.KindRunsOn"/>'s.
        /// </summary>
        public RailKind[] AlsoRunsOn;

        /// <summary>
        /// Other kinds of track this kind's track may join at a junction although
        /// no train runs from one onto the other, or null (issue #433): an explicit
        /// interchange the ruleset allows, such as a link track between a metro and
        /// a main line for delivering trains. Without it, or a train that runs on
        /// both (<see cref="AlsoRunsOn"/>, <see cref="OpenSkylines.Core.Transit.TrainRoutes.KindRunsOn"/>),
        /// the rail editor refuses the junction (<see cref="OpenSkylines.Core.Transit.TrainRoutes.TracksJoin"/>).
        /// </summary>
        public RailKind[] JoinsWith;

        public RailKindRules Clone()
        {
            var copy = (RailKindRules)MemberwiseClone();
            copy.OverheadSystems = (PowerSystem[])OverheadSystems.Clone();
            copy.ThirdRailSystems = (PowerSystem[])ThirdRailSystems.Clone();
            copy.OtherGauges = (int[])OtherGauges?.Clone();
            copy.Electrifications = (Electrification[])Electrifications?.Clone();
            copy.AlsoRunsOn = (RailKind[])AlsoRunsOn?.Clone();
            copy.JoinsWith = (RailKind[])JoinsWith?.Clone();
            return copy;
        }

        /// <summary>The first year its track is built anywhere (0: always): the track menu offers its presets from then (rack 1871, maglev 2004, vacuum tube 2045).</summary>
        public int AvailableYear;

        /// <summary>Its trains call only at stations with airlocks (a vacuum tube: the pods stay at low pressure).</summary>
        public bool Airlocks;

        /// <summary>How its track is drawn: ballast, sleepers and rails; a raised concrete guideway (maglev); or a tube on its supports.</summary>
        public TrackLook Look;

        /// <summary>Whether its presets come with this electrification (see <see cref="Electrifications"/>).</summary>
        public bool Offers(Electrification e) => Electrifications == null || Array.IndexOf(Electrifications, e) >= 0;
    }

    /// <summary>How a kind of track looks (issue #420). Part of the rules, not of a save.</summary>
    public enum TrackLook : byte
    {
        /// <summary>Ballast, sleepers and two rails.</summary>
        Ballasted,
        /// <summary>A raised concrete beam the trains wrap round, its stators along the top edges (a maglev).</summary>
        Guideway,
        /// <summary>A closed tube, the pods inside (a vacuum tube).</summary>
        Tube,
    }

    /// <summary>
    /// One rack system (issue #427): how the rack between the rails is made,
    /// which decides how steep it climbs, how fast trains go on it and what it
    /// costs. Riggenbach's ladder, Abt's two offset bars, Strub's single bar
    /// and Locher's horizontal cogs (the only one for Pilatus's 48 %).
    /// </summary>
    public sealed class RackSystemRules
    {
        /// <summary>Its word in preset ids and the ruleset: "abt", "strub", "riggenbach", "locher".</summary>
        public string Key;

        /// <summary>English, translated when shown (a preset's name).</summary>
        public string Name;

        /// <summary>Steepest grade (0.25 = 25 %).</summary>
        public float MaxGrade;

        /// <summary>Fastest a train climbs or descends on it, m/s: rack track's line speed.</summary>
        public float RackSpeed;

        /// <summary>How much dearer than plain rack track it is, basis points of the track (8 000 = 80 % more).</summary>
        public int CostPremiumBp;

        /// <summary>The year it was first built (Riggenbach 1871, Abt 1885, Locher 1889, Strub 1898): its preset is offered from then.</summary>
        public int AvailableYear;

        public RackSystemRules Clone() => (RackSystemRules)MemberwiseClone();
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

        /// <summary>Cape gauge (#568): Japan's, southern Africa's and Indonesia's narrow main lines.</summary>
        public const int CapeGaugeMm = 1067;

        /// <summary>Lisbon's tramways (#568): narrower than metre gauge, for steep and tight streets; light rail only.</summary>
        public const int LisbonGaugeMm = 900;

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

        /// <summary>Whether trains of one kind also run on another's track by the kind's <see cref="RailKindRules.AlsoRunsOn"/> (rack trains on adhesion track).</summary>
        public bool AlsoRunsOn(RailKind train, RailKind track) =>
            m_Kinds.TryGetValue(train, out RailKindRules k) && k.AlsoRunsOn != null && Array.IndexOf(k.AlsoRunsOn, track) >= 0;

        /// <summary>Whether either kind's <see cref="RailKindRules.JoinsWith"/> names the other: an interchange the rules allow (#433).</summary>
        public bool Interchange(RailKind a, RailKind b) => Lists(a, b) || Lists(b, a);

        bool Lists(RailKind kind, RailKind other) =>
            m_Kinds.TryGetValue(kind, out RailKindRules k) && k.JoinsWith != null && Array.IndexOf(k.JoinsWith, other) >= 0;

        /// <summary>Whether a kind's guideway drives its trains itself, so no wire or third rail is checked (<see cref="RailKindRules.PoweredGuideway"/>).</summary>
        public bool PoweredGuideway(RailKind kind) => m_Kinds.TryGetValue(kind, out RailKindRules k) && k.PoweredGuideway;

        /// <summary>Whether a kind's track may cross roads on the level (<see cref="RailKindRules.LevelCrossings"/>); a kind the rules do not know may.</summary>
        public bool LevelCrossings(RailKind kind) => !m_Kinds.TryGetValue(kind, out RailKindRules k) || k.LevelCrossings;

        /// <summary>Whether a kind's trains call only at stations with airlocks (<see cref="RailKindRules.Airlocks"/>).</summary>
        public bool NeedsAirlocks(RailKind kind) => m_Kinds.TryGetValue(kind, out RailKindRules k) && k.Airlocks;

        /// <summary>How a kind's track is drawn (<see cref="RailKindRules.Look"/>).</summary>
        public TrackLook LookOf(RailKind kind) => m_Kinds.TryGetValue(kind, out RailKindRules k) ? k.Look : TrackLook.Ballasted;

        readonly List<RackSystemRules> m_RackSystems = new List<RackSystemRules>();

        /// <summary>The rack systems rack track's presets come in (issue #427), the usual one first.</summary>
        public IReadOnlyList<RackSystemRules> RackSystems => m_RackSystems;

        public void SetRackSystems(IEnumerable<RackSystemRules> systems)
        {
            m_RackSystems.Clear();
            m_RackSystems.AddRange(systems);
        }

        /// <summary>The rack system with this key, or null.</summary>
        public RackSystemRules RackSystem(string key)
        {
            foreach (RackSystemRules r in m_RackSystems)
            {
                if (r.Key == key) return r;
            }

            return null;
        }

        /// <summary>The first year a section's track is built anywhere: its kind's, or its rack system's when later; 0 for always.</summary>
        public int AvailableYear(RailCrossSection section)
        {
            if (section == null || !m_Kinds.TryGetValue(section.Kind, out RailKindRules k)) return 0;
            int year = k.AvailableYear;
            if (section.Kind == RailKind.Rack && RackSystem(section.RackSystem) is RackSystemRules r) year = Math.Max(year, r.AvailableYear);
            return year;
        }

        /// <summary>Whether a section's track is built in this year (<see cref="AvailableYear(RailCrossSection)"/>).</summary>
        public bool InEra(RailCrossSection section, int year) => year >= AvailableYear(section);

        /// <summary>The steepest a section may climb: its rack system's on rack track, else its kind's.</summary>
        public float MaxGradeOf(RailCrossSection section) =>
            section.Kind == RailKind.Rack && RackSystem(section.RackSystem) is RackSystemRules r ? r.MaxGrade : Kind(section.Kind).MaxGrade;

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

            if (section.Kind == RailKind.Rack && RackSystem(section.RackSystem) is RackSystemRules rack)
            {
                track += track * rack.CostPremiumBp / 10_000;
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
            foreach (RackSystemRules r in m_RackSystems) copy.m_RackSystems.Add(r.Clone());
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
            r.SetGauges(new[] { ("metre", MetreGaugeMm), ("cape", CapeGaugeMm), ("standard", StandardGaugeMm), ("iberian", IberianGaugeMm) });
            r.SetDualGauges(new[] { (IberianGaugeMm, StandardGaugeMm) });
            r.SetKind(RailKind.LightRail, new RailKindRules
            {
                DesignSpeed = 80f * Kmh, TrackSpacing = 3.4f, CessWidth = 0.8f, MastWidth = 0.4f, Interspace = 1.0f,
                MaxGrade = 0.06f, AbsoluteMinRadius = 25f, MaxCantMm = 100, MaxCantDeficiencyMm = 100,
                Clearance = 4.0f, OverheadClearance = 5.6f, ContactWireHeight = 5.0f,
                OverheadSystems = new[] { PowerSystem.Dc750V, PowerSystem.Dc1500V }, ThirdRailSystems = new[] { PowerSystem.Dc750V },
                CostPerTrackMetreCents = 350_000, OverheadPerTrackMetreCents = 60_000, ThirdRailPerTrackMetreCents = 50_000,
                UpkeepPerTrackKmCents = 4_000_000,
                // Every main gauge, and Lisbon's 900 mm tram gauge (#568), which no main line is built to.
                OtherGauges = new[] { LisbonGaugeMm, MetreGaugeMm, CapeGaugeMm, IberianGaugeMm },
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
                LevelCrossings = false,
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
                LevelCrossings = false,
            });
            // Rack railways (#427): metre gauge (standard offered), Swiss practice: 25 % on Abt, Strub or Riggenbach rack
            // (Locher's 48 % takes a ruleset's max_grade), 30 km/h on the rack, 1.5 kV DC or 15 kV wire.
            // Their trains run on light-rail and commuter track too, so a line can climb on rack only where it is steep.
            r.SetKind(RailKind.Rack, new RailKindRules
            {
                GaugeMm = MetreGaugeMm, OtherGauges = new[] { StandardGaugeMm },
                DesignSpeed = 30f * Kmh, TrackSpacing = 3.6f, CessWidth = 0.8f, MastWidth = 0.4f, Interspace = 1.0f,
                MaxGrade = 0.25f, AbsoluteMinRadius = 60f, MaxCantMm = 60, MaxCantDeficiencyMm = 60,
                Clearance = 4.0f, OverheadClearance = 5.3f, ContactWireHeight = 4.8f,
                OverheadSystems = new[] { PowerSystem.Dc1500V, PowerSystem.Ac15kV16Hz7 }, ThirdRailSystems = new[] { PowerSystem.Dc750V },
                Electrifications = new[] { Electrification.None, Electrification.Overhead },
                CostPerTrackMetreCents = 500_000, OverheadPerTrackMetreCents = 70_000, ThirdRailPerTrackMetreCents = 0,
                UpkeepPerTrackKmCents = 6_000_000,
                MaxTracks = 2, AvailableYear = 1871,
                AlsoRunsOn = new[] { RailKind.LightRail, RailKind.Commuter },
            });
            // Maglev (#420): a Transrapid-style guideway for 500 km/h, banked up to 12 degrees (cant 250 + 200 mm deficiency
            // on the nominal 1435 mm: 6.6 km curves at full speed), climbing 10 %; it drives the trains itself.
            // €15 000 a metre of guideway, on its beams.
            r.SetKind(RailKind.Maglev, new RailKindRules
            {
                OtherGauges = Array.Empty<int>(),
                DesignSpeed = 500f * Kmh, TrackSpacing = 5.1f, CessWidth = 1.5f, MastWidth = 0f, Interspace = 1.0f,
                MaxGrade = 0.10f, AbsoluteMinRadius = 350f, MaxCantMm = 250, MaxCantDeficiencyMm = 200,
                Clearance = 4.6f, OverheadClearance = 4.6f, ContactWireHeight = 4.6f,
                Electrifications = new[] { Electrification.None }, PoweredGuideway = true, LevelCrossings = false, MaxTracks = 2, Look = TrackLook.Guideway, AvailableYear = 2004,
                CostPerTrackMetreCents = 1_500_000, OverheadPerTrackMetreCents = 0, ThirdRailPerTrackMetreCents = 0,
                UpkeepPerTrackKmCents = 8_000_000,
            });
            // Vacuum tube (#420): twin low-pressure tubes for pods at 1000 km/h; curves of 21 km at full speed, 6 % at most.
            // €35 000 a metre of tube (pylons, vacuum pumps, airlocks' share).
            r.SetKind(RailKind.VacuumTube, new RailKindRules
            {
                OtherGauges = Array.Empty<int>(),
                DesignSpeed = 1000f * Kmh, TrackSpacing = 5.0f, CessWidth = 1.0f, MastWidth = 0f, Interspace = 1.0f,
                MaxGrade = 0.06f, AbsoluteMinRadius = 1500f, MaxCantMm = 250, MaxCantDeficiencyMm = 300,
                Clearance = 4.5f, OverheadClearance = 4.5f, ContactWireHeight = 4.5f,
                Electrifications = new[] { Electrification.None }, PoweredGuideway = true, LevelCrossings = false, MaxTracks = 2, Look = TrackLook.Tube, Airlocks = true, AvailableYear = 2045,
                CostPerTrackMetreCents = 3_500_000, OverheadPerTrackMetreCents = 0, ThirdRailPerTrackMetreCents = 0,
                UpkeepPerTrackKmCents = 12_000_000,
            });

            // Rack systems (#427), Swiss practice: Abt's two offset bars the commonest (Brünig, Brienz Rothorn),
            // Strub's single flat bar (Jungfraubahn), Riggenbach's ladder (Vitznau-Rigi), Locher's horizontal cogs (Pilatus, 48 %).
            r.SetRackSystems(new[]
            {
                new RackSystemRules { Key = "abt", Name = Localization.Translations.Mark("Rack railway, Abt rack"), MaxGrade = 0.25f, RackSpeed = 30f * Kmh, CostPremiumBp = 0, AvailableYear = 1885 },
                new RackSystemRules { Key = "strub", Name = Localization.Translations.Mark("Rack railway, Strub rack"), MaxGrade = 0.25f, RackSpeed = 30f * Kmh, CostPremiumBp = -500, AvailableYear = 1898 },
                new RackSystemRules { Key = "riggenbach", Name = Localization.Translations.Mark("Rack railway, Riggenbach ladder rack"), MaxGrade = 0.25f, RackSpeed = 20f * Kmh, CostPremiumBp = 1_000, AvailableYear = 1871 },
                new RackSystemRules { Key = "locher", Name = Localization.Translations.Mark("Rack railway, Locher rack"), MaxGrade = 0.48f, RackSpeed = 12f * Kmh, CostPremiumBp = 8_000, AvailableYear = 1889 },
            });

            r.SetOwner(RailKind.Rack, TransportOwner.Municipal);
            r.SetOwner(RailKind.Maglev, TransportOwner.State);
            r.SetOwner(RailKind.VacuumTube, TransportOwner.State);
            r.SetOwner(RailKind.LightRail, TransportOwner.Municipal);
            r.SetOwner(RailKind.Metro, TransportOwner.Municipal);
            r.SetOwner(RailKind.Commuter, TransportOwner.State);
            r.SetOwner(RailKind.Heavy, TransportOwner.State);
            r.SetOwner(RailKind.HighSpeed, TransportOwner.State);
            return r;
        }
    }
}
