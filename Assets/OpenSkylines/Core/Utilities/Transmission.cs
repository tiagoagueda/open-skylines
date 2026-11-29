using System;
using OpenSkylines.Core.Networks;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// The voltage levels of the power network and what changes from one to
    /// the next (issue #249): 400 V, 15 kV, 60 kV, and the national grid's
    /// 150, 220 and 400 kV ("muito alta tensão" in Portugal). Ratings are in
    /// units of 100 V, as everywhere in the utilities.
    ///
    /// <list type="bullet">
    /// <item>Lines join only points of their own voltage; substations
    /// (<see cref="FacilityRole.Transformer"/>) join two levels, so the solver
    /// (<see cref="PowerSolver"/>) carries power across levels through them,
    /// as far as their rating allows, like any other link.</item>
    /// <item>Joule losses (<see cref="LossPpmPerKm"/>): the higher the voltage,
    /// the less is lost carrying the same share of a line's capacity, which is
    /// why bulk power travels at 400 kV.</item>
    /// <item>Lines and substations of 150 kV and up stand on
    /// <see cref="UtilityLayer.PowerTransmission"/>, which every shipped ruleset
    /// gives the state: the state builds and pays for them, and only an
    /// office holding <c>state.grid</c> (god mode) may ask it to
    /// (<c>StateBuilds</c>; gas the ruleset gives the state or a private operator goes the same way).
    /// Grid connections stay the player's to request where the national grid
    /// reaches the map.</item>
    /// </list>
    /// </summary>
    public static class Transmission
    {
        public const ushort LowVoltage = 4;
        public const ushort MediumVoltage = 150;
        public const ushort HighVoltage = 600;
        public const ushort Kv150 = 1500;
        public const ushort Kv220 = 2200;
        public const ushort Kv400 = 4000;

        /// <summary>Lowest rating of the national transmission grid (150 kV).</summary>
        public const ushort TransmissionFrom = Kv150;

        /// <summary>
        /// Share of the power a line loses per kilometre when it runs at its
        /// full capacity, parts per million; it scales with the square of the
        /// load (<see cref="LinkLossWatts"/>). About 5 %/km for a 400 V cable,
        /// 0.5 %/km at 15 kV, 0.15 %/km at 60 kV, 0.02 %/km at 400 kV.
        /// </summary>
        public static long LossPpmPerKm(ushort rating) =>
            rating >= Kv400 ? 200 :
            rating >= Kv220 ? 450 :
            rating >= Kv150 ? 600 :
            rating >= HighVoltage ? 1_500 :
            rating >= 300 ? 2_500 :
            rating >= MediumVoltage ? 5_000 :
            50_000;

        /// <summary>Whether a rating belongs to the national transmission grid (150 kV and up).</summary>
        public static bool IsTransmission(ushort rating) => rating >= TransmissionFrom;

        /// <summary>
        /// Watts a power line loses carrying <paramref name="flow"/>: its loss at
        /// capacity (<see cref="UtilityGraphLink.LossMmPerKmAtCapacity"/>, which a
        /// power line holds in parts per million a km) times the square of its
        /// load, times its length. Integer, so the same on every machine.
        /// Transformers and links without a loss figure lose nothing here.
        /// </summary>
        public static long LinkLossWatts(UtilityGraphLink link, long flow)
        {
            if (link.Kind != UtilityLinkKind.Line || link.Capacity <= 0 || link.LossMmPerKmAtCapacity <= 0 || flow == 0)
            {
                return 0;
            }

            long f = Math.Abs(flow);
            // f² / capacity, without overflowing for the gigawatts of a 400 kV line.
            long squared = f <= 3_000_000_000L ? f * f / link.Capacity : f / link.Capacity * f;
            return squared * link.LossMmPerKmAtCapacity / 1_000 * Math.Max(1, link.LengthM) / 1_000_000;
        }

        /// <summary>What the lines of a solved power network lose, watts.</summary>
        public static long LossWatts(UtilityGraph graph, PowerResult result)
        {
            if (graph == null || result?.LinkFlow == null)
            {
                return 0;
            }

            long total = 0;
            for (int i = 0; i < graph.Links.Count && i < result.LinkFlow.Length; i++)
            {
                total += LinkLossWatts(graph.Links[i], result.LinkFlow[i]);
            }

            return total;
        }

        /// <summary>
        /// Whether power or gas work on <paramref name="layer"/> is the state's
        /// to build: the ruleset gives the layer to the state (or to a private
        /// operator, which <see cref="UtilityRules"/> counts with the state: no
        /// private operator builds on its own) and the municipality may not
        /// build its own there. Such work needs <c>state.grid</c> and costs the
        /// city nothing.
        /// </summary>
        public static bool StateBuilds(UtilityRules rules, UtilityKind kind, UtilityLayer layer)
        {
            if (rules == null || (kind != UtilityKind.Power && kind != UtilityKind.Gas))
            {
                return false;
            }

            UtilityLayerRule rule = rules.Layer(layer);
            return rule.Owner == UtilityOwner.State && !rule.MunicipalMayBuild;
        }

        /// <summary>Whether a power line is the state's to build (<see cref="StateBuilds(UtilityRules, UtilityKind, UtilityLayer)"/>).</summary>
        public static bool StateBuilds(UtilityRules rules, LineType type) => type != null && StateBuilds(rules, type.Kind, type.Layer);

        /// <summary>
        /// Whether a facility is the state's to build. Grid connections and
        /// gas city gates never are: the player requests them and the operator
        /// builds them.
        /// </summary>
        public static bool StateBuilds(UtilityRules rules, FacilityType type) =>
            type != null && type.Role != FacilityRole.OutsideConnection && type.Role != FacilityRole.Consumer && StateBuilds(rules, type.Kind, type.Layer);

        /// <summary>
        /// Whether a line is another level's, so the municipality may neither
        /// build it nor take it out: the rule building refuses by
        /// (<see cref="UtilityRules.PlayerMayBuild"/>), for every utility
        /// (issue #818).
        /// </summary>
        public static bool StateOwns(UtilityRules rules, LineType type) => rules != null && type != null && !rules.PlayerMayBuild(type.Layer);

        /// <summary>
        /// As <see cref="StateOwns(UtilityRules, LineType)"/> for a facility,
        /// with building's exceptions: grid connections and transmitters are
        /// asked for by the player wherever their owner is, and stand-ins are
        /// nobody's.
        /// </summary>
        public static bool StateOwns(UtilityRules rules, FacilityType type) =>
            rules != null && type != null && type.Role != FacilityRole.OutsideConnection && type.Role != FacilityRole.Transmitter &&
            type.Role != FacilityRole.Consumer && !rules.PlayerMayBuild(type.Layer);

        /// <summary>
        /// Whether this is the state's work: asked of the state (the player
        /// acts as it), outside the scenario editor, on something the state
        /// builds. The commands and the utility tool's preview decide with the
        /// same rule: such work skips the municipality's checks and budget.
        /// </summary>
        public static bool IsStateWork(UtilityRules rules, bool asState, bool editor, LineType type) =>
            asState && !editor && StateBuilds(rules, type);

        /// <inheritdoc cref="IsStateWork(UtilityRules, bool, bool, LineType)"/>
        public static bool IsStateWork(UtilityRules rules, bool asState, bool editor, FacilityType type) =>
            asState && !editor && StateBuilds(rules, type);
    }
}
