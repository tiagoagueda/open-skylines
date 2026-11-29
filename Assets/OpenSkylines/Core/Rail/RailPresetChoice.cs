using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Rail
{
    /// <summary>
    /// The railway preset a player is choosing, one axis at a time: kind,
    /// tracks, electrification, power system and gauge. Words can come in any
    /// order ("heavy quad overhead 15kV iberian"), so a pictogram picker and
    /// the console share it. Choosing is local to this computer; laying track
    /// goes through the command queue.
    /// </summary>
    public sealed class RailPresetChoice
    {
        public RailKind Kind = RailKind.Commuter;
        public int Tracks = 2;
        public Electrification Electrification = Electrification.Overhead;

        /// <summary>The power system, or none for the kind's own.</summary>
        public PowerSystem Power;

        /// <summary>The gauge, or 0 for the kind's own; a second gauge makes the track dual gauge.</summary>
        public int GaugeMm;
        public int SecondGaugeMm;

        /// <summary>A preset picked by id (a package's, say); cleared when an axis changes.</summary>
        public string PresetId;

        /// <summary>Takes every axis from a section in use (the rail tool's), so the next words change only theirs; a package's preset stays picked by id.</summary>
        public void From(RailCrossSection section)
        {
            Kind = section.Kind;
            Tracks = section.TrackCount;
            Electrification = section.Electrification;
            Power = section.Power;
            GaugeMm = section.GaugeMm;
            SecondGaugeMm = section.SecondGaugeMm;
            PresetId = RailPresets.IsPackaged(section.Id) ? section.Id : null;
        }

        /// <summary>The section chosen, composed from the rules in force.</summary>
        public RailCrossSection Section(RailRules rules)
        {
            if (PresetId != null && RailPresets.Get(PresetId) is RailCrossSection preset)
            {
                return preset;
            }

            PowerSystem power = Power;
            if (!power.IsNone)
            {
                bool offered = false;
                foreach (PowerSystem p in rules.Kind(Kind).SystemsFor(Electrification))
                {
                    offered |= p == power;
                }

                if (!offered)
                {
                    power = default;   // the new kind or electrification does not use it
                }
            }

            return RailPresets.Compose(Kind, Tracks, Electrification, rules, GaugeMm, SecondGaugeMm, power);
        }

        /// <summary>
        /// Changes the axes the words name: a kind ("heavy", "hs"), a number of
        /// tracks ("quad", "2"), an electrification ("none", "overhead",
        /// "third"), a power system ("15kV", "3kV DC", "25kV 50Hz"), a gauge
        /// ("iberian", "1000mm"), "dual" (dual gauge with the rules' first pair
        /// for the gauge chosen), "single-gauge", or a preset id. Returns the
        /// first word not understood, or null.
        /// </summary>
        public string Apply(IReadOnlyList<string> words, RailRules rules)
        {
            for (int i = 0; i < words.Count; i++)
            {
                string w = words[i];
                if (w.Contains(".") && char.IsLetter(w[0]))
                {
                    if (RailPresets.Get(w) == null)
                    {
                        return w;
                    }

                    PresetId = w;
                    continue;
                }

                PresetId = null;
                if (RailKindExtensions.TryParse(w, out RailKind kind))
                {
                    // A gauge the new kind is not built to gives way to the kind's own.
                    if (kind != Kind && GaugeMm > 0 && !RailPresets.GaugeOptions(kind, rules).Contains((GaugeMm, SecondGaugeMm)))
                    {
                        GaugeMm = SecondGaugeMm = 0;
                    }

                    Kind = kind;
                }
                else if (RailPresets.TryParseTracks(w, out int tracks))
                {
                    Tracks = tracks;
                }
                else if (ElectrificationExtensions.TryParse(w, out Electrification e))
                {
                    Electrification = e;
                }
                else if (rules.TryParseGauge(w, out int gauge))
                {
                    GaugeMm = gauge;
                    SecondGaugeMm = 0;
                }
                else if (w.ToLowerInvariant() == "dual")
                {
                    int own = GaugeMm > 0 ? GaugeMm : rules.Kind(Kind).GaugeMm;
                    SecondGaugeMm = 0;
                    foreach ((int first, int second) in rules.DualGauges)
                    {
                        if (first == own || second == own)
                        {
                            GaugeMm = first;
                            SecondGaugeMm = second;
                            break;
                        }
                    }

                    if (SecondGaugeMm == 0)
                    {
                        return w;
                    }
                }
                else if (w.ToLowerInvariant() == "single-gauge")
                {
                    SecondGaugeMm = 0;
                }
                else if (TryPower(words, ref i, out PowerSystem power))
                {
                    Power = power;
                    if (Electrification == Electrification.None)
                    {
                        Electrification = Electrification.Overhead;
                    }
                }
                else
                {
                    return w;
                }
            }

            return null;
        }

        /// <summary>A power system in one word ("15kV", "750V-DC") or two ("3kV DC", "25kV 50Hz").</summary>
        static bool TryPower(IReadOnlyList<string> words, ref int i, out PowerSystem power)
        {
            string w = words[i];
            string lower = w.ToLowerInvariant();
            if (!(lower.EndsWith("v") || lower.Contains("v-") || lower.Contains("hz") || lower.EndsWith("dc") || lower.EndsWith("ac")))
            {
                power = default;
                return false;
            }

            if (i + 1 < words.Count && PowerSystem.TryParse(w + " " + words[i + 1], out power))
            {
                string next = words[i + 1].ToLowerInvariant();
                if (next == "ac" || next == "dc" || next.EndsWith("hz"))
                {
                    i++;
                    return true;
                }
            }

            return PowerSystem.TryParse(w.Replace("-", " "), out power);
        }
    }

    /// <summary>
    /// The track menu's rows (issue #612): from the railway in hand, the preset
    /// that changes one axis (tracks, electrification, power system or gauge)
    /// and keeps the others where the rules allow them. Only what the ruleset
    /// offers the kind is ever picked.
    /// </summary>
    public static class RailPicker
    {
        /// <summary>
        /// The id of the built preset like <paramref name="current"/> with the
        /// axes given changed, or null when the rules do not offer the kind
        /// that. A change of electrification keeps the power system if the new
        /// one has it, else takes the kind's own.
        /// </summary>
        public static string With(RailCrossSection current, RailRules rules, int? tracks = null, Electrification? electrification = null,
            PowerSystem? power = null, (int gauge, int second)? gauge = null)
        {
            if (current == null || rules == null)
            {
                return null;
            }

            RailKind kind = current.Kind;
            RailKindRules k = rules.Kind(kind);
            int n = tracks ?? current.TrackCount;
            Electrification e = electrification ?? current.Electrification;
            if (n < 1 || n > Math.Max(1, Math.Min(4, k.MaxTracks)) || !RailPresets.Allowed(kind, e, rules))
            {
                return null;
            }

            // An unelectrified line has no power system to choose.
            if (power.HasValue && e == Electrification.None)
            {
                return null;
            }

            PowerSystem p = default;
            if (e != Electrification.None)
            {
                PowerSystem[] offered = k.SystemsFor(e);
                PowerSystem wanted = power ?? current.Power;
                if (Array.IndexOf(offered, wanted) >= 0) p = wanted;
                else if (power.HasValue) return null;
                else p = rules.PowerOf(kind, e);
            }

            (int main, int second) = gauge ?? (current.GaugeMm, current.SecondGaugeMm);
            if (!RailPresets.GaugeOptions(kind, rules).Contains((main, second)))
            {
                // A package's own gauge: changing another axis takes the kind's own.
                if (gauge.HasValue) return null;
                (main, second) = (k.GaugeMm, 0);
            }

            string rack = kind == RailKind.Rack && rules.RackSystems.Count > 0 ? current.RackSystem ?? rules.RackSystems[0].Key : null;
            string id = RailPresets.IdOf(kind, n, e, p, RailPresets.GaugeWord(main, second, rules), rack);
            return RailPresets.Get(id) == null ? null : id;
        }

        /// <summary>Every power system any kind of line is offered, in the order met: the picker's buttons.</summary>
        public static List<PowerSystem> PowerSystems(RailRules rules)
        {
            var result = new List<PowerSystem>();
            foreach (RailKind kind in (RailKind[])Enum.GetValues(typeof(RailKind)))
            {
                foreach (Electrification e in new[] { Electrification.Overhead, Electrification.ThirdRail })
                {
                    if (!RailPresets.Allowed(kind, e, rules)) continue;
                    foreach (PowerSystem p in rules.Kind(kind).SystemsFor(e))
                    {
                        if (!p.IsNone && !result.Contains(p)) result.Add(p);
                    }
                }
            }

            return result;
        }

        /// <summary>Every gauge (and dual pair) any kind of line is offered, narrowest first, single gauges before dual ones.</summary>
        public static List<(int gauge, int second)> Gauges(RailRules rules)
        {
            var result = new List<(int gauge, int second)>();
            foreach (RailKind kind in (RailKind[])Enum.GetValues(typeof(RailKind)))
            {
                foreach ((int gauge, int second) option in RailPresets.GaugeOptions(kind, rules))
                {
                    if (!result.Contains(option)) result.Add(option);
                }
            }

            result.Sort((a, b) =>
            {
                int c = (a.second > 0).CompareTo(b.second > 0);
                if (c != 0) return c;
                c = a.gauge.CompareTo(b.gauge);
                return c != 0 ? c : a.second.CompareTo(b.second);
            });
            return result;
        }

        /// <summary>The gauges a tram's track can be: the light-rail kind's, none of them dual.</summary>
        public static List<int> TramGauges(RailRules rules)
        {
            List<int> gauges = rules.GaugesOf(RailKind.LightRail);
            gauges.Sort();
            return gauges;
        }
    }
}
