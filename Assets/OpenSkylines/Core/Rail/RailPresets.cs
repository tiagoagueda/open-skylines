using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Rail
{
    /// <summary>
    /// Railway presets: one for every kind (light rail, metro, commuter, main
    /// line, high speed), number of tracks (1 to 4), electrification (none,
    /// overhead wire, third rail), power system (each one the rules offer the
    /// kind: 25 kV 50 Hz, 15 kV 16.7 Hz, 3 kV DC...) and gauge (each gauge the rules name, and
    /// dual gauge where they allow it), composed from the engineering rules in
    /// force (<see cref="RailRules"/>), so spacings and clearances follow the
    /// ruleset. Ids read "core.rail.&lt;kind&gt;-&lt;tracks&gt;-&lt;electrification&gt;[-&lt;system&gt;]-&lt;gauge&gt;",
    /// such as "core.rail.heavy-double-overhead-25kv-50hz-iberian" or
    /// "core.rail.heavy-double-none-dual-iberian-standard". High speed has no
    /// third rail (it is limited to <see cref="RailRules.ThirdRailMaxSpeed"/>).
    /// Packages may register more, like road presets. Written for right-hand
    /// running; <see cref="Get(string, TrafficSides)"/> mirrors for the kind's side.
    /// </summary>
    public static class RailPresets
    {
        public const string Prefix = "core.rail.";

        static readonly Dictionary<string, RailCrossSection> s_Registered = new Dictionary<string, RailCrossSection>();
        static readonly List<string> s_Order = new List<string>();
        static readonly HashSet<string> s_BuiltInIds = new HashSet<string>();
        static RailRules s_BuiltFrom;

        static RailPresets() => ResetToBuiltIn();

        /// <summary>The preset a rail tool starts with: double-track commuter line with overhead wire, in the commuter gauge of the rules in force.</summary>
        public static string Default => DefaultId(RailKind.Commuter, 2, Electrification.Overhead, RailRules.Current);

        /// <summary>The id of a kind's preset in the gauge the rules build that kind to.</summary>
        public static string DefaultId(RailKind kind, int tracks, Electrification e, RailRules rules) =>
            IdOf(kind, tracks, e, rules.PowerOf(kind, e), rules.GaugeName(rules.Kind(kind).GaugeMm),
                kind == RailKind.Rack && rules.RackSystems.Count > 0 ? rules.RackSystems[0].Key : null);

        /// <summary>Preset ids, built-in first (by kind, tracks, electrification, gauge), then packages in load order.</summary>
        public static IReadOnlyList<string> Ids
        {
            get
            {
                Refresh();
                return s_Order;
            }
        }

        /// <summary>The presets packages registered (their own, or replacing a built-in one), in load order.</summary>
        public static IEnumerable<string> PackageIds
        {
            get
            {
                Refresh();
                foreach (string id in s_Order)
                {
                    if (!s_BuiltInIds.Contains(id)) yield return id;
                }
            }
        }

        /// <summary>Whether a package registered the preset of this id.</summary>
        public static bool IsPackaged(string id)
        {
            Refresh();
            return id != null && s_Registered.ContainsKey(id) && !s_BuiltInIds.Contains(id);
        }

        /// <summary>A copy of a preset as composed (right-hand running), or null if no preset has that id.</summary>
        public static RailCrossSection Get(string id)
        {
            Refresh();
            return id != null && s_Registered.TryGetValue(id, out RailCrossSection s) ? s.Clone() : null;
        }

        /// <summary>A copy of a preset laid out for the running side its kind keeps to in a game with these sides.</summary>
        public static RailCrossSection Get(string id, TrafficSides sides)
        {
            RailCrossSection s = Get(id);
            return s == null || RailRules.SideOf(s.Kind, sides) == TrafficSide.Right ? s : s.Mirrored();
        }

        /// <summary>Adds or replaces a preset (packages loaded later win). Returns the problems that stopped it, if any.</summary>
        public static List<string> Register(RailCrossSection section)
        {
            Refresh();
            List<string> problems = section.Validate(RailRules.Current);
            if (string.IsNullOrEmpty(section.Id))
            {
                problems.Add("a preset needs an id");
            }

            if (problems.Count > 0)
            {
                return problems;
            }

            if (!s_Registered.ContainsKey(section.Id))
            {
                s_Order.Add(section.Id);
            }

            s_BuiltInIds.Remove(section.Id);
            s_Registered[section.Id] = section.Clone();
            return problems;
        }

        /// <summary>Forgets presets from packages and composes the built-in ones again from the rules in force.</summary>
        public static void ResetToBuiltIn()
        {
            s_Registered.Clear();
            s_Order.Clear();
            s_BuiltInIds.Clear();
            s_BuiltFrom = null;
            Refresh();
        }

        /// <summary>When a new ruleset is in force, the built-in presets are composed again (package presets are kept, after them).</summary>
        static void Refresh()
        {
            if (s_BuiltFrom != null && ReferenceEquals(s_BuiltFrom, RailRules.Current))
            {
                return;
            }

            s_BuiltFrom = RailRules.Current;
            var packaged = new List<string>();
            foreach (string id in s_Order)
            {
                if (s_BuiltInIds.Contains(id))
                {
                    s_Registered.Remove(id);
                }
                else
                {
                    packaged.Add(id);
                }
            }

            s_Order.Clear();
            s_BuiltInIds.Clear();
            foreach (RailCrossSection section in BuiltIn(s_BuiltFrom))
            {
                if (s_Registered.ContainsKey(section.Id))
                {
                    continue;   // a package replaced it
                }

                s_Order.Add(section.Id);
                s_BuiltInIds.Add(section.Id);
                s_Registered[section.Id] = section;
            }

            s_Order.AddRange(packaged);
        }

        public static string TracksWord(int tracks) => tracks switch
        {
            1 => "single",
            2 => "double",
            3 => "triple",
            4 => "quad",
            _ => throw new ArgumentOutOfRangeException(nameof(tracks), "1 to 4 tracks"),
        };

        public static bool TryParseTracks(string word, out int tracks)
        {
            switch ((word ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "1": case "single": tracks = 1; return true;
                case "2": case "double": tracks = 2; return true;
                case "3": case "triple": tracks = 3; return true;
                case "4": case "quad": case "quadruple": case "four": tracks = 4; return true;
                default: tracks = 0; return false;
            }
        }

        /// <summary>A preset id; <paramref name="gauge"/> is a gauge name, or "dual-iberian-standard" (see <see cref="GaugeWord"/>).</summary>
        public static string IdOf(RailKind kind, int tracks, Electrification e, PowerSystem power, string gauge, string rack = null) =>
            Prefix + kind.IdPart() + "-" + TracksWord(tracks) + "-" + e.IdPart() + (e == Electrification.None ? string.Empty : "-" + power.IdPart) + "-" + gauge +
            (string.IsNullOrEmpty(rack) ? string.Empty : "-" + rack);

        /// <summary>The gauge part of an id: "iberian", or "dual-iberian-standard" for dual gauge.</summary>
        public static string GaugeWord(int gaugeMm, int secondGaugeMm, RailRules rules) =>
            secondGaugeMm > 0 ? "dual-" + rules.GaugeName(gaugeMm) + "-" + rules.GaugeName(secondGaugeMm) : rules.GaugeName(gaugeMm);

        /// <summary>The gauges a kind's presets come in: its own first, then the others the rules name, then the dual pairs.</summary>
        public static List<(int gauge, int second)> GaugeOptions(RailKind kind, RailRules rules)
        {
            List<int> gauges = rules.GaugesOf(kind);
            var options = new List<(int, int)>();
            foreach (int g in gauges)
            {
                options.Add((g, 0));
            }

            foreach ((int first, int second) in rules.DualGauges)
            {
                if (gauges.Contains(first) && gauges.Contains(second))
                {
                    options.Add((first, second));
                }
            }

            return options;
        }

        /// <summary>Whether the rules allow this combination as a preset.</summary>
        public static bool Allowed(RailKind kind, Electrification e, RailRules rules) =>
            rules.Kind(kind).Offers(e) && (e != Electrification.ThirdRail || rules.Kind(kind).DesignSpeed <= rules.ThirdRailMaxSpeed + 0.01f);

        /// <summary>Every built-in preset for the rules given.</summary>
        public static IEnumerable<RailCrossSection> BuiltIn(RailRules rules)
        {
            foreach (RailKind kind in (RailKind[])Enum.GetValues(typeof(RailKind)))
            {
                int maxTracks = Math.Max(1, Math.Min(4, rules.Kind(kind).MaxTracks));
                for (int tracks = 1; tracks <= maxTracks; tracks++)
                {
                    foreach (Electrification e in (Electrification[])Enum.GetValues(typeof(Electrification)))
                    {
                        if (!Allowed(kind, e, rules))
                        {
                            continue;
                        }

                        foreach (PowerSystem power in rules.Kind(kind).SystemsFor(e))
                        {
                            foreach ((int gauge, int second) in GaugeOptions(kind, rules))
                            {
                                if (kind == RailKind.Rack && rules.RackSystems.Count > 0)
                                {
                                    // One preset per rack system (#427): Abt, Strub, Riggenbach, Locher.
                                    foreach (RackSystemRules rack in rules.RackSystems)
                                    {
                                        yield return Compose(kind, tracks, e, rules, gauge, second, power, rack);
                                    }

                                    continue;
                                }

                                yield return Compose(kind, tracks, e, rules, gauge, second, power);
                            }
                        }
                    }
                }
            }
        }

        static readonly string[] s_KindNames =
        {
            Translations.Mark("Light rail"), Translations.Mark("Metro"), Translations.Mark("Commuter rail"),
            Translations.Mark("Main line"), Translations.Mark("High-speed line"),
            Translations.Mark("Rack railway"), Translations.Mark("Maglev guideway"), Translations.Mark("Vacuum tube"),
        };

        static readonly string[] s_TrackNames =
        {
            Translations.Mark("single track"), Translations.Mark("double track"), Translations.Mark("triple track"), Translations.Mark("quadruple track"),
        };

        static readonly string[] s_PowerNames =
        {
            Translations.Mark("not electrified"), Translations.Mark("overhead wire"), Translations.Mark("third rail"),
        };

        /// <summary>The untranslated parts of a preset's name: kind, tracks, power (the UI joins their translations).</summary>
        public static (string kind, string tracks, string power) NameParts(RailKind kind, int tracks, Electrification e) =>
            (s_KindNames[(int)kind], s_TrackNames[tracks - 1], s_PowerNames[(int)e]);

        /// <summary>
        /// Composes a formation, right-hand running, left to right: cess, the
        /// tracks a track spacing apart, cess. One track runs both ways; two
        /// run one each way; three put a reversible track between them; four
        /// are paired by direction, slow outside and fast inside, with an
        /// interspace for masts between the pairs when wired. Overhead wire
        /// widens the cess for masts.
        /// </summary>
        public static RailCrossSection Compose(RailKind kind, int tracks, Electrification e, RailRules rules, int gaugeMm = 0, int secondGaugeMm = 0, PowerSystem power = default,
            RackSystemRules rack = null)
        {
            if (kind == RailKind.Rack && rack == null && rules.RackSystems.Count > 0)
            {
                rack = rules.RackSystems[0];
            }

            if (e == Electrification.None)
            {
                power = default;
            }
            else if (power.IsNone)
            {
                power = rules.PowerOf(kind, e);
            }

            if (tracks < 1 || tracks > 4)
            {
                throw new ArgumentOutOfRangeException(nameof(tracks), "1 to 4 tracks");
            }

            RailKindRules k = rules.Kind(kind);
            float cess = k.CessWidth + (e == Electrification.Overhead ? k.MastWidth : 0f);
            int gauge = gaugeMm > 0 ? gaugeMm : k.GaugeMm;
            RailStrip Track(TrackDirection d, TrackRole r) => new RailStrip(RailStripType.Track, k.TrackSpacing, d, r, gauge, secondGaugeMm);

            var strips = new List<RailStrip> { new RailStrip(RailStripType.Cess, cess) };
            switch (tracks)
            {
                case 1:
                    strips.Add(Track(TrackDirection.Both, TrackRole.Main));
                    break;
                case 2:
                    strips.Add(Track(TrackDirection.Backward, TrackRole.Main));
                    strips.Add(Track(TrackDirection.Forward, TrackRole.Main));
                    break;
                case 3:
                    strips.Add(Track(TrackDirection.Backward, TrackRole.Main));
                    strips.Add(Track(TrackDirection.Both, TrackRole.Reversible));
                    strips.Add(Track(TrackDirection.Forward, TrackRole.Main));
                    break;
                default:
                    strips.Add(Track(TrackDirection.Backward, TrackRole.Slow));
                    strips.Add(Track(TrackDirection.Backward, TrackRole.Fast));
                    if (e == Electrification.Overhead)
                    {
                        strips.Add(new RailStrip(RailStripType.Interspace, k.Interspace));
                    }

                    strips.Add(Track(TrackDirection.Forward, TrackRole.Fast));
                    strips.Add(Track(TrackDirection.Forward, TrackRole.Slow));
                    break;
            }

            strips.Add(new RailStrip(RailStripType.Cess, cess));

            float speed = k.DesignSpeed;
            if (e == Electrification.ThirdRail)
            {
                speed = Math.Min(speed, rules.ThirdRailMaxSpeed);
            }

            if (secondGaugeMm > 0)
            {
                speed = Math.Min(speed, rules.DualGaugeMaxSpeed);
            }
            else if (gauge < RailRules.StandardGaugeMm)
            {
                speed = Math.Min(speed, rules.NarrowGaugeMaxSpeed);
            }

            if (rack != null)
            {
                speed = Math.Min(speed, rack.RackSpeed);   // trains climb slowly on the rack (#427)
            }

            float clearance = e == Electrification.Overhead ? k.OverheadClearance : k.Clearance;
            (string kindName, _, _) = NameParts(kind, tracks, e);
            return new RailCrossSection(IdOf(kind, tracks, e, power, GaugeWord(gauge, secondGaugeMm, rules), rack?.Key), rack?.Name ?? kindName, kind, e, power, speed, clearance, strips)
            {
                RackSystem = rack?.Key,
            };
        }
    }
}
