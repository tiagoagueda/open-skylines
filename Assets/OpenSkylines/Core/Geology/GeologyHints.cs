using System.Collections.Generic;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// What OpenStreetMap says about the ground of a real place: wetlands,
    /// beaches and dunes, and quarries and bare rock tagged with what they
    /// dig or expose (<c>resource=*</c>, <c>rock=*</c>, <c>geological=*</c>).
    /// Real maps paint these over their invented geology. A quarry shows the
    /// rock of the country around it, so its unit is spread over a halo.
    /// </summary>
    public static class GeologyHints
    {
        /// <summary>Smallest halo around a quarry or rock outcrop, metres.</summary>
        public const float MinHalo = 400f;

        /// <summary>The unit an OSM element's tags point to, and how far around it to spread it (0 = just the area), or null.</summary>
        public static (GeologyUnit unit, float halo)? Classify(IReadOnlyDictionary<string, string> tags)
        {
            string Tag(string k) => tags.TryGetValue(k, out string v) ? v : null;

            string natural = Tag("natural");
            if (natural == "wetland")
            {
                switch (Tag("wetland"))
                {
                    case "bog": case "string_bog": case "palsa_bog": case "blanket_bog": case "fen":
                        return (GeologyUnit.PeatBog, 0f);
                    case "swamp": case "mangrove":
                        return (GeologyUnit.Alluvium, 0f);
                    default:
                        return (GeologyUnit.CoastalMarsh, 0f);
                }
            }

            if (natural == "sand" || natural == "dune")
            {
                return (GeologyUnit.DuneSand, 0f);
            }

            if (natural == "beach")
            {
                string surface = Tag("surface");
                return surface == null || surface == "sand" ? (GeologyUnit.DuneSand, 0f) : ((GeologyUnit, float)?)null;
            }

            bool dig = Tag("landuse") == "quarry" || natural == "bare_rock" || natural == "cliff" || natural == "scree" ||
                       Tag("man_made") == "mineshaft" || Tag("industrial") == "mine";
            if (!dig)
            {
                return null;
            }

            foreach (string key in new[] { "resource", "rock", "geological", "product" })
            {
                string value = Tag(key);
                if (value == null)
                {
                    continue;
                }

                foreach (string part in value.Split(';'))
                {
                    GeologyUnit? unit = FromRock(part.Trim().ToLowerInvariant());
                    if (unit.HasValue)
                    {
                        // Loose sand and gravel pits mark a river terrace, not a whole region.
                        float halo = unit == GeologyUnit.Alluvium ? 0f : MinHalo;
                        return (unit.Value, halo);
                    }
                }
            }

            return null;
        }

        /// <summary>The unit a rock or resource name belongs to, or null.</summary>
        public static GeologyUnit? FromRock(string rock)
        {
            switch (rock)
            {
                case "sand": case "gravel": case "aggregate": case "sand_and_gravel":
                    return GeologyUnit.Alluvium;
                case "clay": case "kaolin": case "kaolinite": case "brick_clay":
                    return GeologyUnit.ClayVale;
                case "chalk":
                    return GeologyUnit.Chalk;
                case "limestone": case "marble": case "dolomite": case "travertine": case "dolostone":
                    return GeologyUnit.Limestone;
                case "granite": case "gneiss": case "diorite": case "gabbro": case "granodiorite": case "syenite": case "porphyry":
                    return GeologyUnit.Granite;
                case "basalt": case "tuff": case "pumice": case "andesite": case "trachyte": case "volcanic": case "lava":
                    return GeologyUnit.Volcanic;
                case "slate": case "schist": case "shale": case "phyllite": case "quartzite":
                    return GeologyUnit.Schist;
                case "sandstone": case "greywacke": case "conglomerate":
                    return GeologyUnit.Sandstone;
                case "coal": case "lignite": case "anthracite":
                    return GeologyUnit.CoalMeasures;
                case "salt": case "potash": case "gypsum": case "anhydrite": case "halite":
                    return GeologyUnit.SaltBasin;
                case "marl": case "mudstone": case "siltstone":
                    return GeologyUnit.MarlBasin;
                case "peat":
                    return GeologyUnit.PeatBog;
                default:
                    return null;
            }
        }
    }
}
