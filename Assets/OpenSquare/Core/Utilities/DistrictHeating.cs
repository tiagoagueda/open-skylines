using System;
using System.Collections.Generic;
using OpenSquare.Core.Networks;

namespace OpenSquare.Core.Utilities
{
    /// <summary>
    /// District heating's own physics (issue #251): the heat its pipes lose to
    /// the ground, and the gas its boiler plants burn.
    /// <list type="bullet">
    /// <item><b>Pipe losses.</b> A pre-insulated flow and return pair loses
    /// heat to the soil around it by its length, its size and how much warmer
    /// the water is than the ground: <see cref="LossMilliwattsPerMetreKelvin"/>
    /// times the metres times the difference between the water's mean
    /// temperature and the ground's. The water is run hotter the colder it is
    /// outside (<see cref="SupplyDeci"/>, a weather-compensation curve: 70 °C
    /// in summer for hot water, up to 110 °C in a hard frost), and the soil at
    /// pipe depth follows the air at a third of its swing about 10 °C
    /// (<see cref="GroundDeci"/>), so the losses are highest in winter, though
    /// in summer, when the buildings take only their hot water, they are a
    /// larger share of what the plants send out. The losses do not depend on
    /// how much flows, so every pipe that the plants reach draws them, half at
    /// each end, as a consumer that is shed last (<see cref="LossPriority"/>).</item>
    /// <item><b>Boilers burn network gas.</b> A gas-fired heating plant
    /// (<see cref="BurnsNetworkGas"/>) is a consumer on the gas network for
    /// what its heat output takes through its efficiency; where no gas main
    /// reaches it, or the gas network cannot give it all it burns, it gives
    /// no heat at this solve, and the waste heat exchangers and biomass
    /// plants are left to carry the network.</item>
    /// </list>
    /// Whole numbers throughout, worked out afresh at each solve from the
    /// weather and the networks, so nothing new is saved and every machine
    /// gets the same result.
    /// </summary>
    public static class DistrictHeating
    {
        /// <summary>Supply temperature in summer, when the buildings take only their hot water, tenths of a degree.</summary>
        public const int SummerSupplyDeci = 700;

        /// <summary>The hottest the plants run the water, tenths of a degree.</summary>
        public const int MaxSupplyDeci = 1100;

        /// <summary>Return temperature in summer, tenths of a degree; it rises a quarter as fast as the supply.</summary>
        public const int SummerReturnDeci = 400;

        /// <summary>The soil's yearly mean at pipe depth (about 0.8 m), tenths of a degree.</summary>
        public const int GroundMeanDeci = 100;

        /// <summary>How a gas main may stand from the edge of a boiler plant's site to feed it, metres.</summary>
        public const float GasReach = 150f;

        /// <summary>Shedding priority of the pipe losses: above any building, as the pipes stay hot whoever is cut.</summary>
        public const int LossPriority = 100;

        /// <summary>Shedding priority of a boiler plant's gas: after the homes' own (0), before public services (2).</summary>
        public const int BoilerGasPriority = 1;

        /// <summary>
        /// Supply temperature for an outdoor temperature, tenths of a degree:
        /// <see cref="SummerSupplyDeci"/> at or above the heating base
        /// (<see cref="DemandModel.HeatingBelowDeci"/>), four thirds of a
        /// degree hotter for each degree colder, at most <see cref="MaxSupplyDeci"/>.
        /// </summary>
        public static int SupplyDeci(int outdoorDeci) =>
            Math.Min(MaxSupplyDeci, SummerSupplyDeci + Math.Max(0, DemandModel.HeatingBelowDeci - outdoorDeci) * 4 / 3);

        /// <summary>Return temperature for an outdoor temperature, tenths of a degree.</summary>
        public static int ReturnDeci(int outdoorDeci) => SummerReturnDeci + (SupplyDeci(outdoorDeci) - SummerSupplyDeci) / 4;

        /// <summary>The soil's temperature around the pipes, tenths of a degree: the air's swing about the mean, damped to a third.</summary>
        public static int GroundDeci(int outdoorDeci) => GroundMeanDeci + (outdoorDeci - GroundMeanDeci) / 3;

        /// <summary>How much warmer the water is on average than the ground around it, tenths of a degree (never below 0).</summary>
        public static int WaterOverGroundDeci(int outdoorDeci) =>
            Math.Max(0, (SupplyDeci(outdoorDeci) + ReturnDeci(outdoorDeci)) / 2 - GroundDeci(outdoorDeci));

        /// <summary>
        /// The pipe's bore, millimetres, from what it carries, watts: the
        /// catalogue's pipes carry about as the square of their bore (100 mm
        /// 2 MW, 200 mm 8 MW, 400 mm 31 MW).
        /// </summary>
        public static int DiameterMm(long capacityW) => capacityW <= 0 ? 0 : (int)Math.Round(Math.Sqrt(capacityW / 200.0));

        /// <summary>
        /// Heat a flow and return pair of pre-insulated pipes loses, milliwatts
        /// a metre for each degree the water is above the ground (series 2
        /// insulation: about 0.37 W/m·K for 100 mm, 0.49 for 200 mm, 0.74 for 400 mm).
        /// </summary>
        public static long LossMilliwattsPerMetreKelvin(int diameterMm) => diameterMm <= 0 ? 0 : 240 + diameterMm * 5 / 4;

        /// <summary>Heat a pipe of <paramref name="diameterMm"/> and <paramref name="lengthM"/> loses now, watts.</summary>
        public static long LossWatts(int diameterMm, long lengthM, int outdoorDeci) =>
            lengthM <= 0 ? 0 : LossMilliwattsPerMetreKelvin(diameterMm) * lengthM * WaterOverGroundDeci(outdoorDeci) / 10_000;

        /// <summary>
        /// Adds each pipe's losses to a heating network as consumers, half at
        /// each end (<see cref="LossPriority"/>), in link order. Returns the
        /// consumers added. Call it once every pipe is in the graph.
        /// </summary>
        public static List<int> AddPipeLosses(UtilityGraph heating, int outdoorDeci)
        {
            var added = new List<int>();
            if (heating == null)
            {
                return added;
            }

            int links = heating.Links.Count;
            for (int i = 0; i < links; i++)
            {
                UtilityGraphLink l = heating.Links[i];
                // Only laid pipes: a service connection (UtilityGraph.Unlimited) has no bore to lose heat by.
                if (l.Kind != UtilityLinkKind.Line || l.Capacity >= UtilityGraph.Unlimited)
                {
                    continue;
                }

                long loss = LossWatts(DiameterMm(l.Capacity), l.LengthM, outdoorDeci);
                if (loss <= 0)
                {
                    continue;
                }

                long half = loss / 2;
                added.Add(heating.AddConsumer(l.A, loss - half, LossPriority));
                if (half > 0) added.Add(heating.AddConsumer(l.B, half, LossPriority));
            }

            return added;
        }

        /// <summary>Heat lost by the pipes that were served at this solve, watts.</summary>
        public static long ServedLosses(UtilityGraph heating, PowerResult result, List<int> lossConsumers)
        {
            long total = 0;
            if (heating == null || result == null || lossConsumers == null)
            {
                return 0;
            }

            foreach (int c in lossConsumers)
            {
                if (result.Consumer[c] == PowerService.On) total += heating.Consumers[c].Demand;
            }

            return total;
        }

        /// <summary>Whether a heating plant burns gas from the gas network (the gas-fired boiler plant).</summary>
        public static bool BurnsNetworkGas(FacilityType type) =>
            type != null && type.Kind == UtilityKind.Heating && type.Role == FacilityRole.Producer && type.Fuel == PlantFuel.Gas;

        /// <summary>Gas a boiler plant burns to give <paramref name="heatWatts"/>, watts of heat in the fuel.</summary>
        public static long BoilerGasWatts(FacilityType type, long heatWatts) =>
            !BurnsNetworkGas(type) ? 0 : PowerPlants.FuelWatts(type, heatWatts);

        /// <summary>
        /// Takes a boiler that the gas did not reach out of the heating
        /// network: its capacity goes to 0, so a new solve leaves its heat to
        /// the others. Returns whether anything changed.
        /// </summary>
        public static bool CutSource(UtilityGraph heating, int source)
        {
            if (heating == null || source < 0 || source >= heating.Sources.Count || heating.Sources[source].Capacity <= 0)
            {
                return false;
            }

            UtilitySource s = heating.Sources[source];
            s.Capacity = 0;
            heating.Sources[source] = s;
            return true;
        }
    }
}
