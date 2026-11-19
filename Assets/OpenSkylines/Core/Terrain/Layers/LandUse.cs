using UnityEngine;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// Classes of the land-use plan (in the spirit of the French Plan local
    /// d'urbanisme): what may be built where. Stored as one byte per cell; the
    /// numbers are part of the save format, so only ever add new ones.
    /// </summary>
    public enum LandUse : byte
    {
        /// <summary>No rule yet; the scenario has not planned this land.</summary>
        Unplanned = 0,
        Residential = 1,
        Commercial = 2,
        /// <summary>Workshops, warehouses, clean industry.</summary>
        IndustrialLight = 3,
        /// <summary>Polluting industry, quarries, landfills.</summary>
        IndustrialHeavy = 4,
        Agricultural = 5,
        /// <summary>Forest, heath, grassland, wetland: open land with no settlement.</summary>
        Natural = 6,
        /// <summary>Protected nature reserve: nothing polluting, very little building at all.</summary>
        Protected = 7,
        /// <summary>Parks, gardens, sports grounds, cemeteries.</summary>
        Park = 8,
        /// <summary>Railways, ports, airports and other transport land.</summary>
        Transport = 9,
    }

    public static class LandUsePlan
    {
        /// <summary>Name of the land-use plan layer in a map.</summary>
        public const string LayerName = "landuse";

        /// <summary>Plan cells are this many terrain cells wide (16 m on the default 8 m grid).</summary>
        public const int CellFactor = 2;

        public static Color32 Colour(LandUse use) => use switch
        {
            LandUse.Residential => new Color32(110, 200, 90, 255),
            LandUse.Commercial => new Color32(80, 130, 230, 255),
            LandUse.IndustrialLight => new Color32(230, 200, 60, 255),
            LandUse.IndustrialHeavy => new Color32(200, 110, 40, 255),
            LandUse.Agricultural => new Color32(205, 190, 120, 255),
            LandUse.Natural => new Color32(40, 120, 60, 255),
            LandUse.Protected => new Color32(150, 60, 170, 255),
            LandUse.Park => new Color32(120, 220, 170, 255),
            LandUse.Transport => new Color32(140, 140, 150, 255),
            _ => new Color32(0, 0, 0, 0),
        };

        public static string Label(LandUse use) => use switch
        {
            LandUse.IndustrialLight => "Light industry",
            LandUse.IndustrialHeavy => "Heavy industry",
            LandUse.Protected => "Protected reserve",
            _ => use.ToString(),
        };

        /// <summary>Whether a polluting building may be built on land of this class.</summary>
        public static bool AllowsPollutingIndustry(LandUse use) => use == LandUse.IndustrialHeavy;
    }
}
