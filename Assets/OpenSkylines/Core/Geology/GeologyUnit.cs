using System;
using System.Collections.Generic;

using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// A geological unit: a typical sequence of layers from the surface down,
    /// like the units of a geological map. The map stores one unit per 64 m cell
    /// (the "geology" layer); the scenario editor repaints it. One byte; the
    /// numbers are part of the save format, so only ever add new ones.
    /// </summary>
    public enum GeologyUnit : byte
    {
        /// <summary>No data. Read as <see cref="MarlBasin"/>.</summary>
        Unknown = 0,
        /// <summary>River sand and gravel over clay: valley floors and flood plains.</summary>
        Alluvium = 1,
        /// <summary>Estuary clay and peat over sand: marshes, polders, reclaimed land.</summary>
        CoastalMarsh = 2,
        /// <summary>Wind-blown and beach sand along a coast.</summary>
        DuneSand = 3,
        /// <summary>Stiff boulder clay left by ice sheets, over crystalline rock (northern Europe).</summary>
        GlacialTill = 4,
        /// <summary>A thick clay over sand and chalk, like the clay under London or Brussels.</summary>
        ClayVale = 5,
        /// <summary>Chalk downland with a deep water table.</summary>
        Chalk = 6,
        /// <summary>Hard, fissured, karstic limestone with red clay pockets (Mediterranean, Jura, Alps).</summary>
        Limestone = 7,
        /// <summary>Sandstone hills.</summary>
        Sandstone = 8,
        /// <summary>Soft clays, marls and sandstones of a sedimentary basin (Paris, Lisbon, the Molasse).</summary>
        MarlBasin = 9,
        /// <summary>Granite massif under a few metres of weathered grit.</summary>
        Granite = 10,
        /// <summary>Slate and schist uplands.</summary>
        Schist = 11,
        /// <summary>Basalt flows over tuff.</summary>
        Volcanic = 12,
        /// <summary>Mudstones and sandstones with coal seams.</summary>
        CoalMeasures = 13,
        /// <summary>Blanket bog on upland till.</summary>
        PeatBog = 14,
        /// <summary>Clays and marls over a thick bed of rock salt.</summary>
        SaltBasin = 15,
    }

    /// <summary>Something worth extracting. One byte; part of the save format, so only ever add new ones.</summary>
    public enum ResourceKind : byte
    {
        None = 0,
        /// <summary>Sand and gravel for concrete and roads.</summary>
        SandGravel = 1,
        /// <summary>Clay for bricks and tiles.</summary>
        BrickClay = 2,
        /// <summary>Limestone or chalk for cement and crushed aggregate.</summary>
        Limestone = 3,
        /// <summary>Dimension stone for building: granite, sandstone, slate.</summary>
        BuildingStone = 4,
        Coal = 5,
        Oil = 6,
        NaturalGas = 7,
        /// <summary>Metal ores (copper, zinc, lead, iron), lumped together for now.</summary>
        MetalOre = 8,
        Salt = 9,
        /// <summary>Hot water deep enough to heat a district.</summary>
        Geothermal = 10,
    }

    /// <summary>One layer of a unit's sequence.</summary>
    public readonly struct StratumTemplate
    {
        public readonly GroundMaterial Material;

        /// <summary>Typical thickness, metres; 0 for the last layer, which goes down for ever.</summary>
        public readonly float Thickness;

        public StratumTemplate(GroundMaterial material, float thickness)
        {
            Material = material;
            Thickness = thickness;
        }
    }

    /// <summary>
    /// A deposit a unit can hold, in patches of a few kilometres. Either it
    /// fills some of the unit's layers (sand and gravel in the gravel layer,
    /// coal in a coal seam), so it follows them as they thicken and thin, or it
    /// lies at a depth below the surface (oil, gas, hot water, ore bodies).
    /// </summary>
    public readonly struct DepositTemplate
    {
        public readonly ResourceKind Kind;

        /// <summary>First and last layer index the deposit fills, or -1 for a deposit at a fixed depth.</summary>
        public readonly int FirstStratum, LastStratum;

        /// <summary>Depth of the top below the surface, metres (fixed-depth deposits).</summary>
        public readonly float TopDepth;

        /// <summary>Thickness, metres (fixed-depth deposits, or the part of a bottom layer that counts).</summary>
        public readonly float Thickness;

        /// <summary>Share of the unit's area where the deposit is present, per mille (roughly).</summary>
        public readonly int AreaPermille;

        public DepositTemplate(ResourceKind kind, float topDepth, float thickness, int areaPermille)
        {
            Kind = kind;
            FirstStratum = LastStratum = -1;
            TopDepth = topDepth;
            Thickness = thickness;
            AreaPermille = areaPermille;
        }

        public DepositTemplate(ResourceKind kind, int firstStratum, int lastStratum, int areaPermille, float baseThickness)
        {
            Kind = kind;
            FirstStratum = firstStratum;
            LastStratum = lastStratum;
            TopDepth = 0f;
            Thickness = baseThickness;
            AreaPermille = areaPermille;
        }

        public bool InStrata => FirstStratum >= 0;
    }

    /// <summary>The definition of a unit: its layers, its water table and what it may hold.</summary>
    public sealed class GeologyUnitDef
    {
        public GeologyUnit Id;
        public StratumTemplate[] Strata;

        /// <summary>Water table depth below the surface at sea level, metres.</summary>
        public float WaterTableBase;

        /// <summary>How much deeper the water table lies for every 100 m of ground above the sea, metres.</summary>
        public float WaterTableRisePer100m;

        public DepositTemplate[] Deposits = Array.Empty<DepositTemplate>();

        /// <summary>Overlay colour, 0xRRGGBB.</summary>
        public int Rgb;
    }

    /// <summary>The built-in units, broadly covering European geology.</summary>
    public static class GeologyUnits
    {
        static StratumTemplate S(GroundMaterial m, float t = 0f) => new StratumTemplate(m, t);
        static DepositTemplate D(ResourceKind k, float top, float thickness, int area) => new DepositTemplate(k, top, thickness, area);
        static DepositTemplate L(ResourceKind k, int first, int last, int area, float baseThickness = 30f) => new DepositTemplate(k, first, last, area, baseThickness);

        static readonly GeologyUnitDef[] s_Units = Build();

        static GeologyUnitDef[] Build()
        {
            var list = new List<GeologyUnitDef>
            {
                new GeologyUnitDef { Id = GeologyUnit.Alluvium, Rgb = 0xE8DC9A, WaterTableBase = 1.5f, WaterTableRisePer100m = 3f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.5f), S(GroundMaterial.Silt, 3f), S(GroundMaterial.Sand, 6f), S(GroundMaterial.Gravel, 5f), S(GroundMaterial.Clay, 8f), S(GroundMaterial.Mudstone) },
                    Deposits = new[] { L(ResourceKind.SandGravel, 2, 3, 600), L(ResourceKind.BrickClay, 4, 4, 300) } },
                new GeologyUnitDef { Id = GeologyUnit.CoastalMarsh, Rgb = 0x9DB58A, WaterTableBase = 0.6f, WaterTableRisePer100m = 3f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.3f), S(GroundMaterial.Clay, 3f), S(GroundMaterial.Peat, 3f), S(GroundMaterial.Clay, 6f), S(GroundMaterial.Sand, 12f), S(GroundMaterial.Gravel, 4f), S(GroundMaterial.Marl) },
                    Deposits = new[] { L(ResourceKind.BrickClay, 1, 1, 400), L(ResourceKind.SandGravel, 4, 5, 400) } },
                new GeologyUnitDef { Id = GeologyUnit.DuneSand, Rgb = 0xF3E3B3, WaterTableBase = 1.5f, WaterTableRisePer100m = 20f,
                    Strata = new[] { S(GroundMaterial.Sand, 14f), S(GroundMaterial.Clay, 4f), S(GroundMaterial.Sand, 10f), S(GroundMaterial.Marl) },
                    Deposits = new[] { L(ResourceKind.SandGravel, 0, 0, 500) } },
                new GeologyUnitDef { Id = GeologyUnit.GlacialTill, Rgb = 0xA99A84, WaterTableBase = 2f, WaterTableRisePer100m = 4f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.4f), S(GroundMaterial.Till, 14f), S(GroundMaterial.Gravel, 4f), S(GroundMaterial.Granite) },
                    Deposits = new[] { L(ResourceKind.SandGravel, 2, 2, 400), L(ResourceKind.BuildingStone, 3, 3, 150, 40f) } },
                new GeologyUnitDef { Id = GeologyUnit.ClayVale, Rgb = 0xB88A66, WaterTableBase = 3f, WaterTableRisePer100m = 6f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.4f), S(GroundMaterial.Gravel, 3f), S(GroundMaterial.Clay, 35f), S(GroundMaterial.Sand, 10f), S(GroundMaterial.Chalk) },
                    Deposits = new[] { L(ResourceKind.BrickClay, 2, 2, 700), L(ResourceKind.SandGravel, 1, 1, 300) } },
                new GeologyUnitDef { Id = GeologyUnit.Chalk, Rgb = 0xF4F1E4, WaterTableBase = 6f, WaterTableRisePer100m = 30f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.3f), S(GroundMaterial.Clay, 1.5f), S(GroundMaterial.Chalk) },
                    Deposits = new[] { L(ResourceKind.Limestone, 2, 2, 800, 60f) } },
                new GeologyUnitDef { Id = GeologyUnit.Limestone, Rgb = 0xC6C2AE, WaterTableBase = 8f, WaterTableRisePer100m = 35f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.3f), S(GroundMaterial.Clay, 1f), S(GroundMaterial.Limestone, 120f), S(GroundMaterial.Marl, 30f), S(GroundMaterial.Limestone) },
                    Deposits = new[] { L(ResourceKind.Limestone, 2, 2, 800), L(ResourceKind.BuildingStone, 2, 2, 250), D(ResourceKind.MetalOre, 150f, 20f, 30), D(ResourceKind.Oil, 1800f, 40f, 40) } },
                new GeologyUnitDef { Id = GeologyUnit.Sandstone, Rgb = 0xD49A66, WaterTableBase = 4f, WaterTableRisePer100m = 15f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.5f), S(GroundMaterial.Sand, 2f), S(GroundMaterial.Sandstone, 80f), S(GroundMaterial.Mudstone, 40f), S(GroundMaterial.Sandstone) },
                    Deposits = new[] { L(ResourceKind.BuildingStone, 2, 2, 300), L(ResourceKind.SandGravel, 1, 1, 200), D(ResourceKind.NaturalGas, 2500f, 60f, 60), D(ResourceKind.Geothermal, 2000f, 300f, 200) } },
                new GeologyUnitDef { Id = GeologyUnit.MarlBasin, Rgb = 0xD8C99C, WaterTableBase = 3f, WaterTableRisePer100m = 8f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.5f), S(GroundMaterial.Clay, 3f), S(GroundMaterial.Marl, 20f), S(GroundMaterial.Sand, 8f), S(GroundMaterial.Sandstone, 25f), S(GroundMaterial.Limestone, 60f), S(GroundMaterial.Mudstone) },
                    Deposits = new[] { L(ResourceKind.BrickClay, 1, 1, 400), L(ResourceKind.Limestone, 5, 5, 200), D(ResourceKind.Oil, 1500f, 30f, 60), D(ResourceKind.Geothermal, 1800f, 200f, 300) } },
                new GeologyUnitDef { Id = GeologyUnit.Granite, Rgb = 0xC99F9A, WaterTableBase = 2f, WaterTableRisePer100m = 5f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.3f), S(GroundMaterial.Sand, 3f), S(GroundMaterial.Granite) },
                    Deposits = new[] { L(ResourceKind.BuildingStone, 2, 2, 500, 60f), D(ResourceKind.MetalOre, 80f, 40f, 40) } },
                new GeologyUnitDef { Id = GeologyUnit.Schist, Rgb = 0x7D8794, WaterTableBase = 2f, WaterTableRisePer100m = 5f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.3f), S(GroundMaterial.Silt, 2f), S(GroundMaterial.Schist) },
                    Deposits = new[] { L(ResourceKind.BuildingStone, 2, 2, 300, 40f), D(ResourceKind.MetalOre, 60f, 30f, 80) } },
                new GeologyUnitDef { Id = GeologyUnit.Volcanic, Rgb = 0x5B5560, WaterTableBase = 6f, WaterTableRisePer100m = 20f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.4f), S(GroundMaterial.Tuff, 6f), S(GroundMaterial.Basalt, 40f), S(GroundMaterial.Tuff, 15f), S(GroundMaterial.Basalt) },
                    Deposits = new[] { L(ResourceKind.BuildingStone, 2, 2, 400), D(ResourceKind.Geothermal, 800f, 300f, 500) } },
                new GeologyUnitDef { Id = GeologyUnit.CoalMeasures, Rgb = 0x6E6259, WaterTableBase = 3f, WaterTableRisePer100m = 8f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.4f), S(GroundMaterial.Clay, 4f), S(GroundMaterial.Mudstone, 30f), S(GroundMaterial.Coal, 2f), S(GroundMaterial.Sandstone, 20f), S(GroundMaterial.Mudstone, 40f), S(GroundMaterial.Coal, 3f), S(GroundMaterial.Mudstone) },
                    Deposits = new[] { L(ResourceKind.Coal, 3, 3, 700), L(ResourceKind.Coal, 6, 6, 600), L(ResourceKind.BrickClay, 1, 1, 300), D(ResourceKind.NaturalGas, 900f, 30f, 100) } },
                new GeologyUnitDef { Id = GeologyUnit.PeatBog, Rgb = 0x4F4A35, WaterTableBase = 0.3f, WaterTableRisePer100m = 0.5f,
                    Strata = new[] { S(GroundMaterial.Peat, 4f), S(GroundMaterial.Till, 6f), S(GroundMaterial.Granite) } },
                new GeologyUnitDef { Id = GeologyUnit.SaltBasin, Rgb = 0xD7C7DB, WaterTableBase = 3f, WaterTableRisePer100m = 8f,
                    Strata = new[] { S(GroundMaterial.Topsoil, 0.5f), S(GroundMaterial.Clay, 10f), S(GroundMaterial.Marl, 40f), S(GroundMaterial.RockSalt, 80f), S(GroundMaterial.Mudstone) },
                    Deposits = new[] { L(ResourceKind.Salt, 3, 3, 900), D(ResourceKind.NaturalGas, 1500f, 50f, 150), D(ResourceKind.Oil, 1200f, 30f, 80) } },
            };

            var table = new GeologyUnitDef[16];
            foreach (GeologyUnitDef def in list)
            {
                table[(int)def.Id] = def;
            }

            table[0] = table[(int)GeologyUnit.MarlBasin];
            return table;
        }

        /// <summary>Every unit except <see cref="GeologyUnit.Unknown"/>, in id order.</summary>
        public static IEnumerable<GeologyUnit> All
        {
            get
            {
                for (int i = 1; i < s_Units.Length; i++)
                {
                    yield return (GeologyUnit)i;
                }
            }
        }

        /// <summary>The definition of a unit; unknown ids read as <see cref="GeologyUnit.MarlBasin"/>.</summary>
        public static GeologyUnitDef Get(GeologyUnit unit) =>
            (int)unit < s_Units.Length ? s_Units[(int)unit] : s_Units[0];

        public static bool IsKnown(byte value) => value > 0 && value < s_Units.Length;

        /// <summary>Deposit kinds from most to least valuable: the resources map shows the first one present.</summary>
        public static readonly ResourceKind[] ByValue =
        {
            ResourceKind.Oil, ResourceKind.NaturalGas, ResourceKind.MetalOre, ResourceKind.Coal, ResourceKind.Salt,
            ResourceKind.Geothermal, ResourceKind.BuildingStone, ResourceKind.Limestone, ResourceKind.SandGravel, ResourceKind.BrickClay,
        };

        /// <summary>The most valuable kind in a mask of 1 &lt;&lt; (int)kind bits, or None.</summary>
        public static ResourceKind Primary(uint mask)
        {
            foreach (ResourceKind kind in ByValue)
            {
                if ((mask & (1u << (int)kind)) != 0) return kind;
            }

            return ResourceKind.None;
        }

        /// <summary>Resources map colour, 0xRRGGBB.</summary>
        public static int Rgb(ResourceKind kind) => kind switch
        {
            ResourceKind.Oil => 0x1A1A1A,
            ResourceKind.NaturalGas => 0x4FA3E0,
            ResourceKind.MetalOre => 0xC0582B,
            ResourceKind.Coal => 0x5A4A42,
            ResourceKind.Salt => 0xF2EEF7,
            ResourceKind.Geothermal => 0xE04F6A,
            ResourceKind.BuildingStone => 0x9C8FB0,
            ResourceKind.Limestone => 0xE3DDB8,
            ResourceKind.SandGravel => 0xE8C35A,
            ResourceKind.BrickClay => 0xB5653A,
            _ => 0x000000,
        };

        /// <summary>English name, marked for translation by callers that show it.</summary>
        public static string Label(GeologyUnit unit) => unit switch
        {
            GeologyUnit.Alluvium => Translations.Mark("Alluvium"),
            GeologyUnit.CoastalMarsh => Translations.Mark("Coastal marsh"),
            GeologyUnit.DuneSand => Translations.Mark("Dune sand"),
            GeologyUnit.GlacialTill => Translations.Mark("Glacial till"),
            GeologyUnit.ClayVale => Translations.Mark("Clay vale"),
            GeologyUnit.Chalk => Translations.Mark("Chalk"),
            GeologyUnit.Limestone => Translations.Mark("Limestone"),
            GeologyUnit.Sandstone => Translations.Mark("Sandstone"),
            GeologyUnit.MarlBasin => Translations.Mark("Marl basin"),
            GeologyUnit.Granite => Translations.Mark("Granite"),
            GeologyUnit.Schist => Translations.Mark("Schist"),
            GeologyUnit.Volcanic => Translations.Mark("Volcanic"),
            GeologyUnit.CoalMeasures => Translations.Mark("Coal measures"),
            GeologyUnit.PeatBog => Translations.Mark("Peat bog"),
            GeologyUnit.SaltBasin => Translations.Mark("Salt basin"),
            _ => unit.ToString(),
        };

        public static string Label(ResourceKind kind) => kind switch
        {
            ResourceKind.SandGravel => Translations.Mark("Sand and gravel"),
            ResourceKind.BrickClay => Translations.Mark("Brick clay"),
            ResourceKind.Limestone => Translations.Mark("Limestone"),
            ResourceKind.BuildingStone => Translations.Mark("Building stone"),
            ResourceKind.Coal => Translations.Mark("Coal"),
            ResourceKind.Oil => Translations.Mark("Oil"),
            ResourceKind.NaturalGas => Translations.Mark("Natural gas"),
            ResourceKind.MetalOre => Translations.Mark("Metal ore"),
            ResourceKind.Salt => Translations.Mark("Salt"),
            ResourceKind.Geothermal => Translations.Mark("Geothermal"),
            _ => kind.ToString(),
        };
    }
}
