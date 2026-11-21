using OpenSkylines.Core.Underground;

using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// What a layer of the ground is made of. One byte; the numbers are part of
    /// the save format, so only ever add new ones.
    /// </summary>
    public enum GroundMaterial : byte
    {
        None = 0,
        /// <summary>Fill, rubble and old foundations left by people; also what terraforming piles up.</summary>
        MadeGround = 1,
        Topsoil = 2,
        Peat = 3,
        Clay = 4,
        Silt = 5,
        Sand = 6,
        Gravel = 7,
        /// <summary>Glacial till (boulder clay): stiff clay full of stones.</summary>
        Till = 8,
        Chalk = 9,
        Marl = 10,
        Mudstone = 11,
        Sandstone = 12,
        /// <summary>Volcanic ash rock: soft, light, easy to cut.</summary>
        Tuff = 13,
        Limestone = 14,
        /// <summary>Slate, schist and other foliated metamorphic rock.</summary>
        Schist = 15,
        Granite = 16,
        Basalt = 17,
        RockSalt = 18,
        Coal = 19,
    }

    /// <summary>Engineering and water properties of a material, typical values.</summary>
    public readonly struct MaterialProps
    {
        public readonly DigClass Hardness;

        /// <summary>Cost of excavating one cubic metre, in basis points of firm clay or sand (10 000).</summary>
        public readonly int ExcavationCostBp;

        /// <summary>Allowable bearing pressure for a foundation, kPa.</summary>
        public readonly int BearingKPa;

        /// <summary>Hydraulic conductivity, millimetres a day (sand about 10 m a day, clay almost nothing).</summary>
        public readonly int ConductivityMmPerDay;

        /// <summary>Water a saturated cubic metre gives up when drained, per mille (specific yield).</summary>
        public readonly int SpecificYieldPermille;

        /// <summary>Dry density, kilograms per cubic metre.</summary>
        public readonly int DensityKgPerM3;

        /// <summary>Overlay colour, 0xRRGGBB.</summary>
        public readonly int Rgb;

        public MaterialProps(DigClass hardness, int excavationCostBp, int bearingKPa, int conductivityMmPerDay, int specificYieldPermille, int densityKgPerM3, int rgb)
        {
            Hardness = hardness;
            ExcavationCostBp = excavationCostBp;
            BearingKPa = bearingKPa;
            ConductivityMmPerDay = conductivityMmPerDay;
            SpecificYieldPermille = specificYieldPermille;
            DensityKgPerM3 = densityKgPerM3;
            Rgb = rgb;
        }

        /// <summary>Lets water through well enough to be an aquifer (about 0.1 m a day or more).</summary>
        public bool IsPermeable => ConductivityMmPerDay >= 100;

        /// <summary>Soft enough for a tunnel boring machine with an earth-pressure or slurry shield.</summary>
        public bool SuitsSoftGroundTbm => Hardness != DigClass.HardRock;
    }

    /// <summary>The material table. Values are textbook typical figures, rounded.</summary>
    public static class GroundMaterials
    {
        static readonly MaterialProps[] s_Props =
        {
            //               hardness               dig    bearing  K mm/d  Sy‰  kg/m3  colour
            /* None */       new MaterialProps(DigClass.Soil,      10_000,    0,        0,   0,     0, 0x000000),
            /* MadeGround */ new MaterialProps(DigClass.Soil,       9_000,   50,    1_000,  80, 1_700, 0x8C7B6B),
            /* Topsoil */    new MaterialProps(DigClass.Soil,       8_000,   50,      500, 100, 1_300, 0x5B4431),
            /* Peat */       new MaterialProps(DigClass.Soil,      11_000,   20,      100,  50,   300, 0x3E3026),
            /* Clay */       new MaterialProps(DigClass.Soil,      10_000,  150,        1,  20, 1_800, 0xA8744F),
            /* Silt */       new MaterialProps(DigClass.Soil,      10_000,  100,       50,  80, 1_600, 0xB79C7A),
            /* Sand */       new MaterialProps(DigClass.Soil,      10_000,  200,   10_000, 250, 1_650, 0xE2C98B),
            /* Gravel */     new MaterialProps(DigClass.Soil,      11_000,  300,  100_000, 220, 1_900, 0xB9AC97),
            /* Till */       new MaterialProps(DigClass.Soil,      13_000,  300,        5,  30, 2_100, 0x8D7F6A),
            /* Chalk */      new MaterialProps(DigClass.SoftRock,  14_000,  400,    5_000,  10, 1_900, 0xF1EEE2),
            /* Marl */       new MaterialProps(DigClass.SoftRock,  15_000,  400,       10,  20, 2_100, 0xC9BE9C),
            /* Mudstone */   new MaterialProps(DigClass.SoftRock,  16_000,  600,        5,  20, 2_300, 0x7D6E66),
            /* Sandstone */  new MaterialProps(DigClass.SoftRock,  20_000, 1_000,   1_000, 100, 2_300, 0xC98F5A),
            /* Tuff */       new MaterialProps(DigClass.SoftRock,  18_000,  600,      500,  50, 1_500, 0xBFAE8E),
            /* Limestone */  new MaterialProps(DigClass.HardRock,  35_000, 2_000,  20_000,  20, 2_600, 0xD8D3C0),
            /* Schist */     new MaterialProps(DigClass.HardRock,  38_000, 2_000,       50,   5, 2_700, 0x5F6670),
            /* Granite */    new MaterialProps(DigClass.HardRock,  45_000, 4_000,       50,   5, 2_700, 0xB8A6A0),
            /* Basalt */     new MaterialProps(DigClass.HardRock,  42_000, 3_500,    2_000,  10, 2_900, 0x3B3D40),
            /* RockSalt */   new MaterialProps(DigClass.SoftRock,  20_000,  800,        0,   0, 2_200, 0xEDE4F0),
            /* Coal */       new MaterialProps(DigClass.SoftRock,  18_000,  800,      100,  10, 1_350, 0x1E1E1E),
        };

        public static int Count => s_Props.Length;

        public static MaterialProps Props(GroundMaterial material) =>
            (int)material < s_Props.Length ? s_Props[(int)material] : s_Props[0];

        /// <summary>
        /// Extra cost of digging below the water table, basis points on top of the
        /// dry price: dewatering and sealing. Worst in sand and gravel, where water
        /// pours in; least in clay and sound rock.
        /// </summary>
        public static int WetPremiumBp(GroundMaterial material)
        {
            int k = Props(material).ConductivityMmPerDay;
            return k >= 10_000 ? 6_000 : k >= 1_000 ? 4_000 : k >= 50 ? 2_500 : 1_500;
        }

        /// <summary>English name, marked for translation by callers that show it.</summary>
        public static string Label(GroundMaterial material) => material switch
        {
            GroundMaterial.MadeGround => Translations.Mark("Made ground"),
            GroundMaterial.Topsoil => Translations.Mark("Topsoil"),
            GroundMaterial.Peat => Translations.Mark("Peat"),
            GroundMaterial.Clay => Translations.Mark("Clay"),
            GroundMaterial.Silt => Translations.Mark("Silt"),
            GroundMaterial.Sand => Translations.Mark("Sand"),
            GroundMaterial.Gravel => Translations.Mark("Gravel"),
            GroundMaterial.Till => Translations.Mark("Till"),
            GroundMaterial.Chalk => Translations.Mark("Chalk"),
            GroundMaterial.Marl => Translations.Mark("Marl"),
            GroundMaterial.Mudstone => Translations.Mark("Mudstone"),
            GroundMaterial.Sandstone => Translations.Mark("Sandstone"),
            GroundMaterial.Tuff => Translations.Mark("Tuff"),
            GroundMaterial.Limestone => Translations.Mark("Limestone"),
            GroundMaterial.Schist => Translations.Mark("Schist"),
            GroundMaterial.Granite => Translations.Mark("Granite"),
            GroundMaterial.Basalt => Translations.Mark("Basalt"),
            GroundMaterial.RockSalt => Translations.Mark("Rock salt"),
            GroundMaterial.Coal => Translations.Mark("Coal"),
            _ => material.ToString(),
        };
    }
}
