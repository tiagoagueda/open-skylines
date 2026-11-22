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
}
