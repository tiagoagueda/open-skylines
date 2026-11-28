using System;
using OpenSkylines.Core.Networks;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>The pressure a gas line runs at. Worked out from its type, never saved.</summary>
    public enum GasPressureTier : byte
    {
        /// <summary>The polyethylene mains in the streets, at 4 bar: what homes, shops and boilers take.</summary>
        Distribution,
        /// <summary>The steel pipeline from the city gate, at 20 bar: what power plants and large industry take.</summary>
        Transmission,
    }

    /// <summary>
    /// Gas pressure tiers (issue #254). The gas network runs at two pressures,
    /// solved as one network but with separate nodes for each:
    /// <list type="bullet">
    /// <item><b>Transmission</b>, the steel pipeline at 20 bar, and
    /// <b>distribution</b>, the polyethylene mains at 4 bar. A pipeline and a
    /// main that meet at a joint or a road junction do not join there: gas
    /// goes from one to the other only through a <b>pressure regulating
    /// station</b> (<see cref="RegulatorTypeId"/>, up to its capacity), whose
    /// two ends each take lines of both pressures. Every gas source (a city
    /// gate, a gas field's plant) meters and regulates at its own site: it
    /// feeds the pipeline, and the mains laid from its site through its own
    /// regulators.</item>
    /// <item><b>Who takes which.</b> Homes, shops, public buildings and the
    /// district heating boilers take gas from the mains. Gas power plants need
    /// the pipeline's pressure for their turbines (<see cref="NeedsTransmission"/>);
    /// a plant that only a main reaches gets no gas. Industry takes it from a
    /// main where one passes, else straight off a pipeline within reach,
    /// through its own metering station (<see cref="MayTapTransmission"/>).</item>
    /// <item><b>Industrial demand.</b> Besides heating, industry burns gas for
    /// its processes (kilns, furnaces, dryers, steam): <see cref="ProcessWattsPerJob"/>
    /// a job on average, following its shifts (<see cref="ProcessWatts"/>).</item>
    /// </list>
    /// Whole numbers, worked out afresh at each solve; the regulators are
    /// ordinary utility facilities.
    /// </summary>
    public static class GasPressure
    {
        /// <summary>The district pressure regulating station.</summary>
        public const string RegulatorTypeId = "gas.regulator";

        /// <summary>Operating pressure of the steel pipeline, bar.</summary>
        public const int TransmissionBar = 20;

        /// <summary>Operating pressure of the polyethylene mains, bar.</summary>
        public const int DistributionBar = 4;

        /// <summary>
        /// Gas an industrial job burns for its processes, watts, on a week's
        /// average: about 13 MWh a year, a mix of light industry and the
        /// gas-hungry ceramics, glass, paper and chemicals of Portuguese industry.
        /// </summary>
        public const int ProcessWattsPerJob = 1_500;

        /// <summary>The pressure a gas line runs at: the pipeline's layer is transmission, the rest distribution.</summary>
        public static GasPressureTier TierOf(LineType type) =>
            type != null && type.Kind == UtilityKind.Gas && type.Layer == UtilityLayer.GasTransmission ? GasPressureTier.Transmission : GasPressureTier.Distribution;

        /// <summary>Bar a tier runs at.</summary>
        public static int Bar(GasPressureTier tier) => tier == GasPressureTier.Transmission ? TransmissionBar : DistributionBar;

        /// <summary>
        /// Key of a tier's node at a point or road junction (as a voltage is
        /// for power): never 0, so a gas point keyed without its tier is a
        /// mistake that shows (it joins nothing).
        /// </summary>
        public static ushort NodeKey(GasPressureTier tier) => (ushort)(1 + (int)tier);

        /// <summary>A pressure regulating station: joins the pipeline to the mains up to its capacity.</summary>
        public static bool IsRegulator(FacilityType type) =>
            type != null && type.Kind == UtilityKind.Gas && type.Role == FacilityRole.Transformer;

        /// <summary>A gas source (city gate, gas field plant): it feeds both pressures at its own site.</summary>
        public static bool IsSource(FacilityType type) =>
            type != null && type.Kind == UtilityKind.Gas && (type.Role == FacilityRole.OutsideConnection || type.Role == FacilityRole.Producer);

        /// <summary>Gas power plants: their turbines need the pipeline's pressure. District heating boilers burn gas off the mains.</summary>
        public static bool NeedsTransmission(FacilityType type) =>
            type != null && type.Kind == UtilityKind.Power && type.Fuel == PlantFuel.Gas;

        /// <summary>Whether a gas user may take its gas from a line of this tier.</summary>
        public static bool MayTake(FacilityType type, GasPressureTier tier) =>
            tier == GasPressureTier.Transmission || !NeedsTransmission(type);

        /// <summary>Industry takes gas straight off a pipeline when no main reaches it; other buildings only from a main.</summary>
        public static bool MayTapTransmission(ConsumerCategory category) => category == ConsumerCategory.Industrial;

        /// <summary>Neither heating nor cooling: the industrial power profile's shape alone.</summary>
        static readonly WeatherSample s_Mild = new WeatherSample(DemandModel.HeatingBelowDeci + 20, 0, 0, 0);

        /// <summary>
        /// Gas <paramref name="units"/> jobs burn for their processes now,
        /// watts: <see cref="ProcessWattsPerJob"/> on average, shaped by the
        /// industrial shifts and weekends (the shape of its electricity, without
        /// the weather). Nothing for other categories.
        /// </summary>
        public static long ProcessWatts(ConsumerCategory category, int units, long calendarMs)
        {
            if (category != ConsumerCategory.Industrial || units <= 0)
            {
                return 0;
            }

            long mean = DemandModel.MeanPerUnit(UtilityKind.Power, ConsumerCategory.Industrial);
            long now = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Industrial, units, calendarMs, s_Mild);
            return mean <= 0 ? 0 : now * ProcessWattsPerJob / mean;
        }

        /// <summary>Gas a building burns now, watts: its heat and cooking (<see cref="DemandModel.GasWatts"/>) and industry's processes.</summary>
        public static long BuildingWatts(ConsumerCategory category, int units, int heatUnits, in WeatherSample weather, bool gasHeating, long calendarMs) =>
            DemandModel.GasWatts(category, heatUnits, weather, gasHeating) + ProcessWatts(category, units, calendarMs);

        /// <summary>
        /// The gas side of a utility graph's pressure tiers, for the solver and
        /// tests: a regulator between a transmission node and a distribution
        /// node, up to <paramref name="capacity"/> watts.
        /// </summary>
        public static int AddRegulator(UtilityGraph graph, int transmissionNode, int distributionNode, long capacity, int tag = -1)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            return graph.AddTransformer(transmissionNode, distributionNode, Math.Max(0L, capacity), tag);
        }
    }
}
