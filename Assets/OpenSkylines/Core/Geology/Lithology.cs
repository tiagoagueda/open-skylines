using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// Reads the words a geological map uses for its rocks and turns them
    /// into one of our <see cref="GeologyUnit"/>s (issue #131). Understands
    /// the INSPIRE lithology code list (<c>impureCarbonateSedimentaryRock</c>,
    /// <c>diamicton</c>...), as the pan-European EGDI map speaks it, and
    /// plain descriptions in English, Portuguese, French and Spanish, as
    /// national maps write them ("Calcários e margas", "Aluviões",
    /// "Granitos porfiróides"). The first rock word in the text wins, since
    /// maps name the dominant rock first; the age decides between a river
    /// deposit and an old basin fill for loose sediments.
    /// </summary>
    public static class Lithology
    {
        /// <summary>The kinds of rock words, before the age is taken into account.</summary>
        enum Kind : byte
        {
            /// <summary>A word that looks like a rock but says nothing ("calcareous" in "calcareous sandstone").</summary>
            Skip,
            Peat,
            Till,
            Dune,
            Marsh,
            Alluvium,
            LooseCoarse,
            LooseFine,
            Sandstone,
            Mudstone,
            Chalk,
            Limestone,
            Evaporite,
            Coal,
            Plutonic,
            Volcanic,
            Metamorphic,
            Sediment,
        }

        // Accent-free, lower-case word beginnings. At one position the longest wins.
        static readonly (string stem, Kind kind)[] Stems =
        {
            ("calcareous", Kind.Skip), ("sandy", Kind.Skip), ("silty", Kind.Skip), ("clayey", Kind.Skip),
            ("arenos", Kind.Skip), ("argilos", Kind.Skip), ("margos", Kind.Skip), ("anthropogenic", Kind.Skip),
            ("artificial", Kind.Skip), ("water", Kind.Skip), ("plano de agua", Kind.Skip),

            ("peat", Kind.Peat), ("turfa", Kind.Peat), ("tourbe", Kind.Peat), ("turba", Kind.Peat),

            ("till", Kind.Till), ("diamict", Kind.Till), ("boulder clay", Kind.Till), ("moraine", Kind.Till),
            ("morain", Kind.Till), ("moren", Kind.Till), ("glacial", Kind.Till), ("glaciar", Kind.Till),

            ("dune", Kind.Dune), ("duna", Kind.Dune), ("aeolian", Kind.Dune), ("eolian", Kind.Dune), ("eolic", Kind.Dune),

            ("marsh", Kind.Marsh), ("salt marsh", Kind.Marsh), ("estuar", Kind.Marsh), ("tidal", Kind.Marsh), ("lagoon", Kind.Marsh),
            ("lagun", Kind.Marsh), ("lagunar", Kind.Marsh), ("sapal", Kind.Marsh), ("marais", Kind.Marsh), ("vasa", Kind.Marsh),
            ("vase", Kind.Marsh), ("mangrove", Kind.Marsh), ("polder", Kind.Marsh), ("marisma", Kind.Marsh),

            ("alluvi", Kind.Alluvium), ("aluvi", Kind.Alluvium), ("fluvial", Kind.Alluvium), ("fluviat", Kind.Alluvium),
            ("terrace", Kind.Alluvium), ("terraco", Kind.Alluvium), ("terrasse", Kind.Alluvium), ("terraza", Kind.Alluvium),
            ("colluvi", Kind.Alluvium), ("coluvi", Kind.Alluvium),

            ("sand", Kind.LooseCoarse), ("gravel", Kind.LooseCoarse), ("areia", Kind.LooseCoarse), ("cascalh", Kind.LooseCoarse),
            ("seixo", Kind.LooseCoarse), ("sable", Kind.LooseCoarse), ("gravier", Kind.LooseCoarse), ("cailloutis", Kind.LooseCoarse),
            ("arena", Kind.LooseCoarse), ("grava", Kind.LooseCoarse), ("clastic sediment", Kind.LooseCoarse),

            ("clay", Kind.LooseFine), ("silt", Kind.LooseFine), ("mud", Kind.LooseFine), ("loess", Kind.LooseFine),
            ("loam", Kind.LooseFine), ("argila", Kind.LooseFine), ("argile", Kind.LooseFine), ("arcilla", Kind.LooseFine),
            ("limon", Kind.LooseFine), ("lehm", Kind.LooseFine), ("lodo", Kind.LooseFine),

            ("sandstone", Kind.Sandstone), ("arenit", Kind.Sandstone), ("gres", Kind.Sandstone), ("conglomer", Kind.Sandstone),
            ("breccia", Kind.Sandstone), ("brecha", Kind.Sandstone), ("breche", Kind.Sandstone), ("arkose", Kind.Sandstone),
            ("arcose", Kind.Sandstone), ("wacke", Kind.Sandstone), ("clastic", Kind.Sandstone), ("siliciclastic", Kind.Sandstone),
            ("molasse", Kind.Sandstone), ("arenisca", Kind.Sandstone),

            ("mudstone", Kind.Mudstone), ("siltstone", Kind.Mudstone), ("claystone", Kind.Mudstone), ("shale", Kind.Mudstone),
            ("marl", Kind.Mudstone), ("marga", Kind.Mudstone), ("marne", Kind.Mudstone), ("argilit", Kind.Mudstone),
            ("pelit", Kind.Mudstone), ("flysch", Kind.Mudstone), ("impure carbonat", Kind.Mudstone), ("lutit", Kind.Mudstone),

            ("chalk", Kind.Chalk), ("craie", Kind.Chalk), ("tuffeau", Kind.Chalk),

            ("limestone", Kind.Limestone), ("calcar", Kind.Limestone), ("caliza", Kind.Limestone), ("calcaire", Kind.Limestone),
            ("dolomit", Kind.Limestone), ("dolostone", Kind.Limestone), ("carbonat", Kind.Limestone), ("marble", Kind.Limestone),
            ("marmore", Kind.Limestone), ("marbre", Kind.Limestone), ("marmol", Kind.Limestone), ("travertin", Kind.Limestone),
            ("karst", Kind.Limestone), ("calcit", Kind.Limestone),

            ("evaporit", Kind.Evaporite), ("salt", Kind.Evaporite), ("salgema", Kind.Evaporite), ("sal gema", Kind.Evaporite),
            ("halit", Kind.Evaporite), ("gypsum", Kind.Evaporite), ("gesso", Kind.Evaporite), ("gypse", Kind.Evaporite),
            ("yeso", Kind.Evaporite), ("anhydrit", Kind.Evaporite), ("anidrit", Kind.Evaporite),

            ("coal", Kind.Coal), ("lignit", Kind.Coal), ("carvao", Kind.Coal), ("hulha", Kind.Coal), ("houille", Kind.Coal),
            ("charbon", Kind.Coal), ("carbon", Kind.Skip), ("organic rich", Kind.Coal),

            ("granit", Kind.Plutonic), ("granodiorit", Kind.Plutonic), ("tonalit", Kind.Plutonic), ("diorit", Kind.Plutonic),
            ("gabbr", Kind.Plutonic), ("gabro", Kind.Plutonic), ("syenit", Kind.Plutonic), ("sienit", Kind.Plutonic),
            ("plutonic", Kind.Plutonic), ("plutonit", Kind.Plutonic), ("gneiss", Kind.Plutonic),
            ("gnaiss", Kind.Plutonic), ("orthogneiss", Kind.Plutonic), ("ortognaiss", Kind.Plutonic), ("migmatit", Kind.Plutonic),
            ("granulit", Kind.Plutonic), ("peridotit", Kind.Plutonic), ("pegmatit", Kind.Plutonic), ("porphyr", Kind.Plutonic),
            ("porfir", Kind.Plutonic), ("igneous", Kind.Plutonic), ("phaneritic", Kind.Plutonic), ("intrusiv", Kind.Plutonic),
            ("rochas magmaticas intrusivas", Kind.Plutonic), ("magmatic", Kind.Plutonic), ("magmatit", Kind.Plutonic),

            ("basalt", Kind.Volcanic), ("andesit", Kind.Volcanic), ("rhyolit", Kind.Volcanic), ("riolit", Kind.Volcanic),
            ("dacit", Kind.Volcanic), ("trachyt", Kind.Volcanic), ("traquit", Kind.Volcanic), ("tuff", Kind.Volcanic),
            ("tufo", Kind.Volcanic), ("pyroclast", Kind.Volcanic), ("piroclast", Kind.Volcanic), ("volcan", Kind.Volcanic),
            ("vulcan", Kind.Volcanic), ("ignimbrit", Kind.Volcanic), ("tephra", Kind.Volcanic), ("lava", Kind.Volcanic),
            ("phonolit", Kind.Volcanic), ("fonolit", Kind.Volcanic), ("pumice", Kind.Volcanic), ("spilit", Kind.Volcanic),
            ("aphanitic", Kind.Volcanic), ("fine grained igneous", Kind.Volcanic), ("extrusiv", Kind.Volcanic),
            ("rochas magmaticas extrusivas", Kind.Volcanic),

            ("schist", Kind.Metamorphic), ("xist", Kind.Metamorphic), ("slate", Kind.Metamorphic), ("ardosi", Kind.Metamorphic),
            ("ardoise", Kind.Metamorphic), ("pizarra", Kind.Metamorphic), ("esquist", Kind.Metamorphic), ("phyllit", Kind.Metamorphic),
            ("filit", Kind.Metamorphic), ("quartzit", Kind.Metamorphic), ("cuarcit", Kind.Metamorphic), ("hornfels", Kind.Metamorphic),
            ("cornean", Kind.Metamorphic), ("amphibolit", Kind.Metamorphic), ("anfibolit", Kind.Metamorphic),
            ("metamorph", Kind.Metamorphic), ("metamorf", Kind.Metamorphic), ("metasediment", Kind.Metamorphic),
            ("greywacke", Kind.Metamorphic), ("graywacke", Kind.Metamorphic), ("grauvaq", Kind.Metamorphic),
            ("micaschist", Kind.Metamorphic), ("serpentinit", Kind.Metamorphic), ("eclogit", Kind.Metamorphic),

            ("sediment", Kind.Sediment), ("deposit", Kind.Sediment), ("unconsolidat", Kind.Sediment), ("cobertura", Kind.Sediment),
        };

        static readonly string[] YoungStems = { "quatern", "holocen", "pleistocen", "plistocen", "recent", "actual" };

        /// <summary>
        /// The unit a geological map's description of a unit belongs to, or
        /// null when the text names no rock we know (water, made ground, an
        /// unnamed formation): the game's invented geology fills those.
        /// </summary>
        /// <param name="lithology">What the rock is: an INSPIRE lithology term or a free description. Several can be joined; the first rock word wins.</param>
        /// <param name="age">The unit's age, any language ("Quaternary", "Holocénico", "miocene"); null when unknown.</param>
        public static GeologyUnit? Classify(string lithology, string age = null)
        {
            Kind? kind = FirstKind(Normalise(lithology));
            if (!kind.HasValue) return null;
            string a = Normalise(age);
            bool young = a.Length == 0 || HasWordStarting(a, YoungStems);
            bool knownOld = a.Length > 0 && !young;
            switch (kind.Value)
            {
                case Kind.Peat: return GeologyUnit.PeatBog;
                case Kind.Till: return GeologyUnit.GlacialTill;
                case Kind.Dune: return GeologyUnit.DuneSand;
                case Kind.Marsh: return GeologyUnit.CoastalMarsh;
                case Kind.Alluvium: return GeologyUnit.Alluvium;
                case Kind.LooseCoarse: return knownOld ? GeologyUnit.MarlBasin : GeologyUnit.Alluvium;
                case Kind.LooseFine: return knownOld ? GeologyUnit.ClayVale : GeologyUnit.Alluvium;
                case Kind.Sediment: return knownOld ? GeologyUnit.MarlBasin : GeologyUnit.Alluvium;
                case Kind.Sandstone: return GeologyUnit.Sandstone;
                case Kind.Mudstone: return GeologyUnit.MarlBasin;
                case Kind.Chalk: return GeologyUnit.Chalk;
                case Kind.Limestone: return GeologyUnit.Limestone;
                case Kind.Evaporite: return GeologyUnit.SaltBasin;
                case Kind.Coal: return young && a.Length > 0 ? GeologyUnit.PeatBog : GeologyUnit.CoalMeasures;
                case Kind.Plutonic: return GeologyUnit.Granite;
                case Kind.Volcanic: return GeologyUnit.Volcanic;
                case Kind.Metamorphic: return GeologyUnit.Schist;
                default: return null;
            }
        }

        /// <summary>
        /// Lower case, no accents, camelCase split into words
        /// ("impureCarbonateSedimentaryRock" becomes "impure carbonate sedimentary rock").
        /// </summary>
        public static string Normalise(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string decomposed = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length + 8);
            char previous = ' ';
            foreach (char c in decomposed)
            {
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
                if (category == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsUpper(c) && char.IsLower(previous)) sb.Append(' ');
                sb.Append(char.IsLetter(c) ? char.ToLowerInvariant(c) : c == '_' || c == '-' ? ' ' : c);
                previous = c;
            }

            return sb.ToString();
        }

        static Kind? FirstKind(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (!char.IsLetter(text[i]) || (i > 0 && char.IsLetter(text[i - 1]))) continue;
                int bestLength = 0;
                Kind best = Kind.Skip;
                foreach ((string stem, Kind kind) in Stems)
                {
                    if (stem.Length > bestLength && i + stem.Length <= text.Length && string.CompareOrdinal(text, i, stem, 0, stem.Length) == 0)
                    {
                        bestLength = stem.Length;
                        best = kind;
                    }
                }

                if (bestLength == 0) continue;
                if (best != Kind.Skip) return best;
                i += bestLength - 1; // past the word that says nothing
            }

            return null;
        }

        static bool HasWordStarting(string text, IReadOnlyList<string> stems)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (!char.IsLetter(text[i]) || (i > 0 && char.IsLetter(text[i - 1]))) continue;
                foreach (string stem in stems)
                {
                    if (i + stem.Length <= text.Length && string.CompareOrdinal(text, i, stem, 0, stem.Length) == 0) return true;
                }
            }

            return false;
        }
    }
}
