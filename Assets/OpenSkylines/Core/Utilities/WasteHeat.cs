using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>Heat a plant or a works gives off near a heat exchanger, watts, and where it stands.</summary>
    public readonly struct WasteHeatSource
    {
        public readonly float X, Z;

        /// <summary>Half the side of its site, metres: the reach is measured from its edge.</summary>
        public readonly float HalfSize;

        /// <summary>Recoverable heat it gives off now, watts.</summary>
        public readonly long Watts;

        public WasteHeatSource(float x, float z, float halfSize, long watts)
        {
            X = x;
            Z = z;
            HalfSize = Math.Max(0f, halfSize);
            Watts = Math.Max(0, watts);
        }
    }

    /// <summary>A heat exchanger on the district heating network: where it stands and the most it can pass.</summary>
    public readonly struct WasteHeatExchanger
    {
        public readonly float X, Z, HalfSize;
        public readonly long Capacity;

        public WasteHeatExchanger(float x, float z, float halfSize, long capacity)
        {
            X = x;
            Z = z;
            HalfSize = Math.Max(0f, halfSize);
            Capacity = Math.Max(0, capacity);
        }
    }

    /// <summary>
    /// District heating fed by waste heat (issue #250). A heat exchanger
    /// (<see cref="FacilityType.HeatRecovery"/>) placed next to thermal
    /// power plants and industry takes the heat they would otherwise throw
    /// away into the heating network, up to its own rating:
    /// <list type="bullet">
    /// <item>Power plants: <see cref="FacilityType.WasteHeatPermille"/> watts of heat for each watt they
    /// generate at this solve (a waste-to-energy plant gives about two of heat for one of electricity).
    /// A plant that is idle or cut gives nothing.</item>
    /// <item>Industry: <see cref="IndustryPermille"/> of the electricity its powered buildings draw
    /// (furnaces, compressors, process cooling), so it follows their shifts, weekends and outages.</item>
    /// </list>
    /// Only what lies within <see cref="Reach"/> of the exchanger's site counts.
    /// The season enters through the network: in winter the buildings take
    /// all the exchangers can give; in summer only their hot water, so the
    /// exchangers run below what is available. Each source's heat goes once:
    /// exchangers in the order given (the caller sorts them by entity) take
    /// from the sources in the order given, so the result is the same on
    /// every machine. Nothing is kept between solves, so nothing is saved:
    /// the exchangers themselves are utility facilities, saved with the rest.
    /// </summary>
    public static class WasteHeat
    {
        /// <summary>The heat exchanger's facility type.</summary>
        public const string ExchangerTypeId = "heat.waste_heat_exchanger";

        /// <summary>How far from the edge of the exchanger's site a plant or works may stand, metres (edge to edge).</summary>
        public const float Reach = 300f;

        /// <summary>Recoverable heat from industry, thousandths of the electricity it draws.</summary>
        public const int IndustryPermille = 400;

        /// <summary>
        /// A heating source's place in the network's merit order, euro cents a
        /// megawatt-hour of heat (<see cref="UtilitySource.Merit"/>): the fuel it
        /// burns through its efficiency. Waste heat costs nothing, so the
        /// exchangers are drawn on first and the boilers make up the rest.
        /// </summary>
        public static long HeatMeritCentsPerMwh(FacilityType type) => type?.Id switch
        {
            "heat.boiler_plant" => (long)Math.Round(UtilityCosts.GasCentsPerKwh * 1000 / UtilityCosts.GasBoilerEfficiency),
            "heat.biomass_plant" => (long)Math.Round(UtilityCosts.BiomassCentsPerKwh * 1000 / UtilityCosts.BiomassEfficiency),
            _ => 0,
        };

        /// <summary>Heat recoverable from a plant generating <paramref name="generatedWatts"/> now.</summary>
        public static long FromPlant(FacilityType plant, long generatedWatts) =>
            plant == null || plant.WasteHeatPermille <= 0 || generatedWatts <= 0 ? 0 : generatedWatts * plant.WasteHeatPermille / 1000;

        /// <summary>Heat recoverable from industry drawing <paramref name="drawWatts"/> of electricity now.</summary>
        public static long FromIndustry(long drawWatts) => drawWatts <= 0 ? 0 : drawWatts * IndustryPermille / 1000;

        /// <summary>Whether a source stands within reach of an exchanger: the gap between their sites is at most <see cref="Reach"/>.</summary>
        public static bool InReach(in WasteHeatExchanger exchanger, in WasteHeatSource source)
        {
            double dx = exchanger.X - source.X;
            double dz = exchanger.Z - source.Z;
            double gap = Math.Sqrt(dx * dx + dz * dz) - exchanger.HalfSize - source.HalfSize;
            return gap <= Reach;
        }

        /// <summary>
        /// The heat each exchanger can pass into the network now, watts: what
        /// the sources within its reach give off, at most its capacity, each
        /// source's heat shared out once, first come first served.
        /// </summary>
        public static long[] Available(IReadOnlyList<WasteHeatExchanger> exchangers, IReadOnlyList<WasteHeatSource> sources)
        {
            var result = new long[exchangers.Count];
            var left = new long[sources.Count];
            for (int s = 0; s < sources.Count; s++)
            {
                left[s] = sources[s].Watts;
            }

            for (int e = 0; e < exchangers.Count; e++)
            {
                WasteHeatExchanger x = exchangers[e];
                long room = x.Capacity;
                for (int s = 0; s < sources.Count && room > 0; s++)
                {
                    if (left[s] <= 0 || !InReach(x, sources[s]))
                    {
                        continue;
                    }

                    long take = Math.Min(room, left[s]);
                    left[s] -= take;
                    room -= take;
                }

                result[e] = x.Capacity - room;
            }

            return result;
        }
    }
}
