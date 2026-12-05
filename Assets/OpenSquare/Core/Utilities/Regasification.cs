using System;
using OpenSquare.Core.Roads;

namespace OpenSquare.Core.Utilities
{
    /// <summary>
    /// LNG regasification terminals (issue #428; docs/TRANSIT.md "Tankers and
    /// their terminals"): the vaporisers and send-out compressors beside an LNG
    /// jetty's tanks turn the carriers' liquefied gas back into gas and feed it
    /// into the 20 bar gas pipeline, a source of the gas network beside or
    /// instead of the city gate. It gives gas only while a jetty within
    /// <see cref="JettyReachMetres"/> handles gas and takes an LNG carrier; the
    /// gas it sends out comes in by ship (booked on the tanker trade, its calls
    /// and fires drawn as any other), bought at <see cref="LngCentsPerKwh"/>.
    /// In the merit order it comes after the city gate (<see cref="MeritCentsPerMwh"/>):
    /// a town with both draws LNG for what the gate cannot give. Pure.
    /// </summary>
    public static class Regasification
    {
        /// <summary>The terminal's facility type in <see cref="UtilityCatalog"/>.</summary>
        public const string TypeId = "gas.regasification";

        /// <summary>The placed asset that is an LNG jetty (the ports package's tanker jetty), which the needs list offers to pick (#829).</summary>
        public const string JettyAssetId = "core.europe-ports/tanker-jetty";

        /// <summary>Furthest the terminal stands from the LNG jetty it takes its cargoes from (the pipes between them), metres.</summary>
        public const float JettyReachMetres = 2_000f;

        /// <summary>Energy in a tonne of LNG, kWh (lower heating value, about 49 MJ/kg).</summary>
        public const double KwhPerTonne = 13_500;

        /// <summary>What shipping, the terminal's own use and boil-off add to the bulk gas price, cents a kWh.</summary>
        public const double LngMarkupCentsPerKwh = 0.8;

        /// <summary>After the city gate (0) and the town's own wells (-1): LNG makes up what they cannot give.</summary>
        public const long MeritCentsPerMwh = 1;

        public static bool IsTerminal(FacilityType type) => type != null && type.Id == TypeId;

        /// <summary>What a kWh of regasified LNG costs, cents: the ruleset's bulk gas price and the markup.</summary>
        public static double LngCentsPerKwh(RoadCostRules prices) => (prices ?? RoadCostRules.Current).BulkGasCentsPerKwh + LngMarkupCentsPerKwh;

        /// <summary>What the terminal can send out, watts: its capacity with an LNG jetty in reach, else nothing.</summary>
        public static long Capacity(FacilityType type, bool jettyInReach) => IsTerminal(type) && jettyInReach ? Math.Max(0, type.Capacity) : 0;

        /// <summary>Kilograms of LNG sent out at <paramref name="outputWatts"/> over <paramref name="elapsedMs"/>.</summary>
        public static long LngKg(long outputWatts, long elapsedMs)
        {
            if (outputWatts <= 0 || elapsedMs <= 0) return 0;
            double kwh = outputWatts / 1000.0 * (elapsedMs / 3_600_000.0);
            return (long)Math.Round(kwh / KwhPerTonne * 1000.0);
        }
    }
}
