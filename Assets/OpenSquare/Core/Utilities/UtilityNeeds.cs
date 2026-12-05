using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;

namespace OpenSquare.Core.Utilities
{
    /// <summary>
    /// One thing a facility needs around it before it works (issue #609),
    /// beyond being placed. Content names them in snake_case.
    /// </summary>
    public enum FacilityNeed : byte
    {
        /// <summary>A line, main, pipe or cable of its kind joined to it (its main, high-voltage, inlet or pipeline side).</summary>
        Line,
        /// <summary>A line on its other side: a transformer's low voltage, a pump's or works' outlet, a regulator's mains.</summary>
        SecondLine,
        /// <summary>Something on its inlet side that supplies it: a grid connection, a plant, a water source, a city gate.</summary>
        Supply,
        /// <summary>Electricity to run: a power line of 15 kV or below near it, with power on it.</summary>
        Electricity,
        /// <summary>Gas at the 20 bar pipeline's pressure within reach.</summary>
        GasPipeline,
        /// <summary>Gas from a main or the pipeline within reach.</summary>
        GasMains,
        /// <summary>Raw water: a water treatment works its mains reach.</summary>
        Treatment,
        /// <summary>A wind turbine: a wind farm substation its array cables reach.</summary>
        WindSubstation,
        /// <summary>A wind farm substation: turbines cabled to it.</summary>
        Turbines,
        /// <summary>A dam's reservoir to draw from.</summary>
        Dam,
        /// <summary>An LNG jetty near it.</summary>
        LngJetty,
    }

    /// <summary>A need as a type declares it: what, and optionally the type whose tool provides it (else <see cref="UtilityNeeds.Tool"/> works it out).</summary>
    public readonly struct UtilityNeed : IEquatable<UtilityNeed>
    {
        public readonly FacilityNeed Kind;

        /// <summary>A line or facility type id the content names for the missing part, or null.</summary>
        public readonly string With;

        public UtilityNeed(FacilityNeed kind, string with = null)
        {
            Kind = kind;
            With = with;
        }

        public bool Equals(UtilityNeed other) => Kind == other.Kind && With == other.With;
        public override bool Equals(object obj) => obj is UtilityNeed other && Equals(other);
        public override int GetHashCode() => (int)Kind * 397 ^ (With?.GetHashCode() ?? 0);
        public override string ToString() => With == null ? UtilityContentReader.Snake(Kind.ToString()) : UtilityContentReader.Snake(Kind.ToString()) + ":" + With;
    }

    /// <summary>
    /// What each type needs to work (issue #609), for the tool's hint, the
    /// selected card's checklist and docs/NEEDS.md. The lists are package data
    /// (the <c>needs</c> table of a utilities file; the base game's in
    /// <c>core.utilities/utilities/needs.lua</c>); <see cref="BuiltIn"/> is
    /// the copy for the built-in table, kept the same by
    /// <c>UtilityContentTests</c>. What a need says and which tool provides it
    /// are worked out here from the type.
    /// </summary>
    public static class UtilityNeeds
    {
        /// <summary>The HUD tool that draws a dam, which no utility type stands for.</summary>
        public const string DamToolId = "water.dam";

        /// <summary>The base game's needs by facility type, in the content's words, space separated.</summary>
        public static readonly IReadOnlyDictionary<string, string> BuiltIn = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["power.grid_hv"] = "line",
            ["power.grid_150"] = "line",
            ["power.grid_220"] = "line",
            ["power.grid_400"] = "line",
            ["power.grid_mv"] = "line",
            ["power.substation_150"] = "line second_line supply",
            ["power.substation_220"] = "line second_line supply",
            ["power.substation_400"] = "line second_line supply",
            ["power.substation_400_220"] = "line second_line supply",
            ["power.substation_400_150"] = "line second_line supply",
            ["power.substation"] = "line second_line supply",
            ["power.transformer"] = "line second_line supply",
            ["power.substation_compact"] = "line second_line supply",
            ["power.transformer_compact"] = "line second_line supply",
            ["power.solar"] = "line",
            ["power.solar_plant"] = "line",
            ["power.waste_to_energy"] = "line",
            ["power.small_hydro"] = "line",
            ["power.gas_ccgt"] = "line gas_pipeline",
            ["power.gas_peaker"] = "line gas_pipeline",
            ["power.coal"] = "line",
            ["power.nuclear"] = "line",
            ["power.biomass"] = "line",
            ["power.oil"] = "line",
            ["power.large_hydro"] = "line dam",
            ["power.battery"] = "line",
            ["power.pumped_storage"] = "line",
            ["power.wind_turbine"] = "line wind_substation",
            ["power.wind_turbine_offshore"] = "line wind_substation",
            ["power.wind_substation"] = "line turbines supply:power.grid_hv",
            ["power.wind_substation_mv"] = "line turbines supply:power.grid_mv",
            ["water.bulk_connection"] = "line",
            ["water.river_works"] = "line electricity",
            ["water.river_intake"] = "line electricity treatment",
            ["water.lake_intake"] = "line electricity treatment",
            ["water.reservoir_intake"] = "line electricity treatment dam",
            ["water.treatment_works"] = "line second_line electricity supply:water.river_intake",
            ["water.well"] = "line electricity",
            ["water.wellfield"] = "line electricity",
            ["water.desalination"] = "line electricity",
            ["water.reservoir"] = "line supply",
            ["water.tower"] = "line supply",
            ["water.pump"] = "line second_line electricity supply",
            ["water.pump_small"] = "line second_line electricity supply",
            ["sewage.connection"] = "line",
            ["sewage.treatment_small"] = "line electricity",
            ["sewage.treatment_large"] = "line electricity",
            ["sewage.lift"] = "line second_line electricity",
            ["storm.outfall"] = "line",
            ["storm.basin"] = "line",
            ["storm.pump"] = "line second_line electricity",
            ["gas.city_gate"] = "line",
            ["gas.regulator"] = "line second_line supply",
            ["gas.well"] = "line",
            ["gas.regasification"] = "line lng_jetty",
            ["fibre.exchange"] = "line electricity",
            ["copper.exchange"] = "line electricity",
            ["coax.headend"] = "line electricity",
            ["radio.tv_transmitter"] = "electricity",
            ["radio.cell_mast"] = "electricity",
            ["radio.small_cell"] = "electricity",
            ["heat.boiler_plant"] = "line gas_mains",
            ["heat.biomass_plant"] = "line",
            ["heat.waste_heat_exchanger"] = "line",
        };

        /// <summary>The needs written as <see cref="BuiltIn"/> writes them.</summary>
        public static UtilityNeed[] Parse(string words) =>
            words.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(w => ParseOne(w, out UtilityNeed n) ? n : throw new ArgumentException($"'{w}' is not a need")).ToArray();

        /// <summary>One need as content writes it: <c>supply</c>, or <c>supply:power.grid_hv</c> to name the type that provides it.</summary>
        public static bool ParseOne(string word, out UtilityNeed need)
        {
            int colon = word.IndexOf(':');
            string name = colon < 0 ? word : word.Substring(0, colon);
            string with = colon < 0 ? null : word.Substring(colon + 1);
            foreach (FacilityNeed kind in (FacilityNeed[])System.Enum.GetValues(typeof(FacilityNeed)))
            {
                if (UtilityContentReader.Snake(kind.ToString()) == name && with != string.Empty)
                {
                    need = new UtilityNeed(kind, with);
                    return true;
                }
            }

            need = default;
            return false;
        }

        /// <summary>Gives the built-in table's facilities their needs.</summary>
        public static void ApplyBuiltIn(IEnumerable<FacilityType> facilities)
        {
            foreach (FacilityType f in facilities)
            {
                if (BuiltIn.TryGetValue(f.Id, out string words)) f.Needs = Parse(words);
            }
        }

        /// <summary>What a need says, translated: the part to build or to have.</summary>
        public static string Text(FacilityType type, UtilityNeed need)
        {
            switch (need.Kind)
            {
                case FacilityNeed.Line:
                    return type.Kind switch
                    {
                        UtilityKind.Power when type.Rating == WindFarms.ArrayRating => Translations.T("An array cable joined to it"),
                        UtilityKind.Power => Translations.T("A {0} power line joined to it", UtilityCatalog.Voltage(type.Rating)),
                        UtilityKind.Water => Translations.T("A water main joined to it"),
                        UtilityKind.Sewage => Translations.T("A sewer joined to it"),
                        UtilityKind.Storm => Translations.T("A storm drain joined to it"),
                        UtilityKind.Gas when GasPressure.IsRegulator(type) => Translations.T("The 20 bar gas pipeline joined to it"),
                        UtilityKind.Gas => Translations.T("A gas main or pipeline joined to it"),
                        UtilityKind.Fibre => Translations.T("A fibre cable joined to it"),
                        UtilityKind.Copper => Translations.T("A telephone line joined to it"),
                        UtilityKind.Coax => Translations.T("A cable television cable joined to it"),
                        UtilityKind.Heating => Translations.T("A district heating pipe joined to it"),
                        _ => Translations.T("A line joined to it"),
                    };
                case FacilityNeed.SecondLine:
                    return type.Kind switch
                    {
                        UtilityKind.Power when type.LowRating == WindFarms.ArrayRating => Translations.T("Array cables from its turbines"),
                        UtilityKind.Power => Translations.T("A {0} power line on its low-voltage side", UtilityCatalog.Voltage(type.LowRating)),
                        UtilityKind.Sewage => Translations.T("A rising main on from it"),
                        UtilityKind.Storm => Translations.T("A storm drain on from its outlet"),
                        UtilityKind.Gas => Translations.T("A 4 bar gas main on from its outlet"),
                        _ => Translations.T("A water main on from its outlet"),
                    };
                case FacilityNeed.Supply:
                    if (type.Role == FacilityRole.WaterTreatment) return Translations.T("A raw water intake feeding its inlet");
                    if (WindFarms.IsSubstation(type)) return Translations.T("A grid connection: its other side reaching the national grid or a power plant");
                    return type.Kind switch
                    {
                        UtilityKind.Power => Translations.T("A grid connection or a power plant feeding it"),
                        UtilityKind.Gas => Translations.T("A gas supply feeding it: a city gate, a well or an LNG terminal"),
                        _ => Translations.T("A water source feeding it"),
                    };
                case FacilityNeed.Electricity:
                    return Translations.T("Electricity: a power line of 15 kV or below near it, with power on it");
                case FacilityNeed.GasPipeline:
                    return Translations.T("Gas at 20 bar: the gas pipeline running past it, with gas in it");
                case FacilityNeed.GasMains:
                    return Translations.T("Gas to burn: a gas main running past it, with gas in it");
                case FacilityNeed.Treatment:
                    return Translations.T("A water treatment works on its mains: raw water is not fit to drink");
                case FacilityNeed.WindSubstation:
                    return Translations.T("A wind farm substation its array cables reach");
                case FacilityNeed.Turbines:
                    return Translations.T("Wind turbines cabled to it");
                case FacilityNeed.Dam:
                    return Translations.T("A dam's reservoir to draw from");
                default:
                    return Translations.T("An LNG jetty near it");
            }
        }

        /// <summary>The checklist's text for the tool, before placing: each need on its own line under a heading; null when it needs nothing.</summary>
        public static string Hint(FacilityType type)
        {
            if (type?.Needs == null || type.Needs.Length == 0) return null;
            return Translations.T("To work, this needs:") + " " + string.Join(" · ", type.Needs.Select(n => Text(type, n)));
        }

        /// <summary>
        /// What provides a missing need: a line or facility type id (the
        /// utility tool picks it) or <see cref="DamToolId"/>; null when no
        /// tool builds it. What the content names wins.
        /// </summary>
        public static string Tool(FacilityType type, UtilityNeed need, IReadOnlyList<LineType> lines, IReadOnlyList<FacilityType> facilities)
        {
            if (need.With != null && (lines.Any(l => l.Id == need.With) || facilities.Any(f => f.Id == need.With))) return need.With;
            // A retired type is offered nowhere (issue #604): not as a missing part either.
            string Facility(Func<FacilityType, bool> which) => facilities.FirstOrDefault(f => f.Family != UtilityFamilies.Retired && which(f))?.Id;
            string Line(Func<LineType, bool> which) => lines.FirstOrDefault(l => l.Family != UtilityFamilies.Retired && which(l))?.Id;
            switch (need.Kind)
            {
                case FacilityNeed.Line:
                    if (GasPressure.IsRegulator(type)) return Line(l => l.Kind == UtilityKind.Gas && GasPressure.TierOf(l) == GasPressureTier.Transmission);
                    return LineFor(type, type.Rating, lines);
                case FacilityNeed.SecondLine:
                    if (type.Kind == UtilityKind.Sewage) return Line(l => l.Kind == UtilityKind.Sewage && l.RisingMain);
                    if (type.Kind == UtilityKind.Gas) return Line(l => l.Kind == UtilityKind.Gas && GasPressure.TierOf(l) == GasPressureTier.Distribution);
                    return LineFor(type, type.LowRating, lines);
                case FacilityNeed.Supply:
                    if (type.Role == FacilityRole.WaterTreatment) return Facility(f => f.Kind == UtilityKind.Water && f.RawWater);
                    // A connection at its own voltage, else any of its kind.
                    return Facility(f => f.Kind == type.Kind && f.Role == FacilityRole.OutsideConnection && (type.Kind != UtilityKind.Power || f.Rating == type.Rating))
                        ?? Facility(f => f.Kind == type.Kind && f.Role == FacilityRole.OutsideConnection);
                case FacilityNeed.Electricity:
                    return Line(l => l.Kind == UtilityKind.Power && l.Rating == 150) ?? Line(l => l.Kind == UtilityKind.Power && l.Rating < 150);
                case FacilityNeed.GasPipeline:
                    return Line(l => l.Kind == UtilityKind.Gas && GasPressure.TierOf(l) == GasPressureTier.Transmission);
                case FacilityNeed.GasMains:
                    return Line(l => l.Kind == UtilityKind.Gas && GasPressure.TierOf(l) == GasPressureTier.Distribution);
                case FacilityNeed.Treatment:
                    return Facility(f => f.Role == FacilityRole.WaterTreatment);
                case FacilityNeed.WindSubstation:
                    return Facility(WindFarms.IsSubstation);
                case FacilityNeed.Turbines:
                    return Facility(WindFarms.IsTurbine);
                case FacilityNeed.Dam:
                    return DamToolId;
                case FacilityNeed.LngJetty:
                    return Regasification.JettyAssetId;
                default:
                    return null;
            }
        }

        /// <summary>The line of the type's kind (for power, of this voltage); for water mains, the first big enough for what it handles.</summary>
        static string LineFor(FacilityType type, ushort rating, IReadOnlyList<LineType> lines)
        {
            List<LineType> fit = lines.Where(l => l.Kind == type.Kind && (type.Kind != UtilityKind.Power || l.Rating == rating) && !l.RisingMain).ToList();
            if (type.Kind == UtilityKind.Water) return (fit.FirstOrDefault(l => l.Capacity >= type.Capacity) ?? fit.LastOrDefault())?.Id;
            return fit.FirstOrDefault()?.Id;
        }
    }

    /// <summary>
    /// What a facility reaches in the graph of the last solve, whatever the
    /// capacities: the checklist's ticks for what is farther than a joined line.
    /// </summary>
    public static class UtilityReach
    {
        /// <summary>
        /// Whether a facility's source reaches <paramref name="start"/> (or a
        /// reservoir with water does) against the flow of pumps, without going
        /// through the links tagged <paramref name="self"/> (the facility's
        /// own). Sources with no tag (rooftop panels) do not count, nor does
        /// the facility itself.
        /// </summary>
        public static bool Supplied(UtilityGraph graph, int start, int self)
        {
            var feeds = new HashSet<int>();
            foreach (UtilitySource s in graph.Sources)
            {
                if (s.Tag != -1 && s.Tag != self && !s.Storage) feeds.Add(s.Node);
            }

            foreach (UtilityReservoir r in graph.Reservoirs)
            {
                if (r.HasWater && r.Tag != self) feeds.Add(r.Node);
            }

            return Walk(graph, start, self, upstream: true, (node, _) => feeds.Contains(node));
        }

        /// <summary>Whether water leaving <paramref name="start"/> reaches the inlet of a treatment works.</summary>
        public static bool ReachesTreatment(UtilityGraph graph, int start)
        {
            var inlets = new HashSet<int>(graph.Links.Where(l => l.Treats).Select(l => l.A));
            return Walk(graph, start, -1, upstream: false, (node, _) => inlets.Contains(node));
        }

        static bool Walk(UtilityGraph graph, int start, int self, bool upstream, Func<int, UtilityGraph, bool> found)
        {
            if (start < 0 || start >= graph.Nodes.Count) return false;
            var next = new List<int>[graph.Nodes.Count];
            foreach (UtilityGraphLink l in graph.Links)
            {
                if (self != -1 && l.Tag == self && l.Kind != UtilityLinkKind.Line) continue;
                bool oneWay = l.Kind == UtilityLinkKind.Pump;
                // Down the flow a pump goes A to B only; up it, B to A only.
                if (!oneWay || !upstream) (next[l.A] ??= new List<int>()).Add(l.B);
                if (!oneWay || upstream) (next[l.B] ??= new List<int>()).Add(l.A);
            }

            var seen = new bool[graph.Nodes.Count];
            var stack = new Stack<int>();
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int v = stack.Pop();
                if (found(v, graph)) return true;
                if (next[v] == null) continue;
                foreach (int w in next[v])
                {
                    if (!seen[w])
                    {
                        seen[w] = true;
                        stack.Push(w);
                    }
                }
            }

            return false;
        }
    }
}
