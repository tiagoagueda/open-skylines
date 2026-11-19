using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// The layers a utility is split into, each with its own owner (see
    /// <see cref="UtilityRules"/>). Part of the save format.
    /// </summary>
    public enum UtilityLayer : byte
    {
        PowerGeneration,
        /// <summary>The national high-voltage grid (150 kV and up in Portugal).</summary>
        PowerTransmission,
        /// <summary>High-voltage distribution (60 kV in Portugal) and HV/MV substations.</summary>
        PowerHighVoltage,
        /// <summary>Medium-voltage distribution (10, 15, 30 kV).</summary>
        PowerMediumVoltage,
        /// <summary>Low-voltage distribution (400 V) to buildings, with the MV/LV transformers that feed it (public "postos de transformação" belong to the low-voltage concession in Portugal).</summary>
        PowerLowVoltage,
        /// <summary>Taking raw water from rivers, the ground or the sea, and treating it.</summary>
        WaterSources,
        /// <summary>Bulk supply: trunk mains of 400 mm and up ("alta" in Portugal).</summary>
        WaterBulk,
        /// <summary>Street mains to buildings, with their service reservoirs, towers and booster pumps ("baixa" in Portugal).</summary>
        WaterDistribution,
    }

    /// <summary>What a placed utility facility does in the network.</summary>
    public enum FacilityRole : byte
    {
        /// <summary>Where a national or regional network reaches the map.</summary>
        OutsideConnection,
        /// <summary>A power plant or a water source with its treatment.</summary>
        Producer,
        /// <summary>Joins two voltage levels.</summary>
        Transformer,
        /// <summary>A water tank or service reservoir.</summary>
        Reservoir,
        /// <summary>A booster pumping station.</summary>
        Pump,
        /// <summary>A stand-in for buildings until zoning arrives: a block of homes or jobs.</summary>
        Consumer,
    }

    /// <summary>How a producer's output varies.</summary>
    public enum OutputProfile : byte
    {
        Constant,
        /// <summary>Follows the sun (see <see cref="Climate.SolarFactorPermille"/>).</summary>
        Solar,
        /// <summary>Follows the river's seasonal flow.</summary>
        RiverFlow,
    }

    /// <summary>Where a facility may stand.</summary>
    public enum SiteRequirement : byte
    {
        Anywhere,
        /// <summary>Within reach of a river, lake or reservoir.</summary>
        FreshWater,
        /// <summary>Within reach of the sea.</summary>
        Sea,
    }

    /// <summary>A kind of power line, cable or water pipe the player can lay.</summary>
    public sealed class LineType
    {
        public string Id;
        /// <summary>English, translated when shown; may hold {0} for <see cref="NameArgument"/>.</summary>
        public string Name;

        /// <summary>The number in the name (a pipe's diameter), or 0.</summary>
        public int NameArgument;

        public UtilityKind Kind;
        public UtilityLayer Layer;

        /// <summary>Power: voltage in units of 100 V. Water: inner diameter in millimetres. Same meaning as <see cref="UndergroundModule.Rating"/>.</summary>
        public ushort Rating;

        /// <summary>Watts, or millilitres per second.</summary>
        public long Capacity;

        /// <summary>Water: head lost per km at full capacity, in millimetres.</summary>
        public long LossMmPerKmAtCapacity;

        public bool Overhead;

        /// <summary>Building cost per kilometre, in euro cents.</summary>
        public long CostCentsPerKm;

        /// <summary>Water: whether buildings may connect straight to it (not to trunk mains).</summary>
        public bool ServiceConnections = true;
    }

    /// <summary>A kind of utility facility the player or the map places.</summary>
    public sealed class FacilityType
    {
        public string Id;
        public string Name;
        public UtilityKind Kind;
        public UtilityLayer Layer;
        public FacilityRole Role;

        /// <summary>Power: voltage of the side lines connect to (for a transformer, the high side), units of 100 V.</summary>
        public ushort Rating;

        /// <summary>Transformer: voltage of the low side, units of 100 V.</summary>
        public ushort LowRating;

        /// <summary>Watts, or millilitres per second: output, throughput or rating.</summary>
        public long Capacity;

        public OutputProfile Output;

        /// <summary>Water: head at the outlet above the facility's ground, millimetres (pumps, plants, tanks).</summary>
        public long HeadAboveGroundMm;

        /// <summary>Reservoir: volume held, litres.</summary>
        public long StorageLitres;

        /// <summary>Electricity used per cubic metre of water handled, in watt-hours (pumping, treatment, desalination).</summary>
        public long WhPerM3;

        public SiteRequirement Site;

        /// <summary>Side of the square footprint, metres.</summary>
        public float Size;

        public long CostCents;

        /// <summary>Consumer stand-in: what it represents.</summary>
        public ConsumerCategory Category;
        public int Units;
        public int Floors;
    }

    /// <summary>
    /// The line and facility types of the base game, at real sizes and
    /// ratings, typical of Portuguese and European practice. Content
    /// definitions in a package will replace this table (see the roadmap's
    /// content definitions); until then mods cannot add types.
    /// </summary>
    public static class UtilityCatalog
    {
        /// <summary>Design velocity for sizing water pipes, metres per second.</summary>
        public const double PipeDesignVelocity = 1.5;

        /// <summary>Hazen-Williams roughness coefficient for ductile iron or PE pipe.</summary>
        public const double HazenWilliamsC = 130;

        public static readonly IReadOnlyList<LineType> Lines;
        public static readonly IReadOnlyList<FacilityType> Facilities;

        static UtilityCatalog()
        {
            var lines = new List<LineType>
            {
                Power("power.lv_cable", Translations.Mark("Low-voltage cable, 400 V"), UtilityLayer.PowerLowVoltage, 4, 200_000, false, 6_000_000),
                Power("power.lv_overhead", Translations.Mark("Low-voltage overhead line, 400 V"), UtilityLayer.PowerLowVoltage, 4, 120_000, true, 2_500_000),
                Power("power.mv_cable", Translations.Mark("Medium-voltage cable, 15 kV"), UtilityLayer.PowerMediumVoltage, 150, 7_000_000, false, 15_000_000),
                Power("power.mv_overhead", Translations.Mark("Medium-voltage overhead line, 15 kV"), UtilityLayer.PowerMediumVoltage, 150, 8_000_000, true, 4_500_000),
                Power("power.hv_overhead", Translations.Mark("High-voltage overhead line, 60 kV"), UtilityLayer.PowerHighVoltage, 600, 60_000_000, true, 20_000_000),
                Power("power.hv_cable", Translations.Mark("High-voltage cable, 60 kV"), UtilityLayer.PowerHighVoltage, 600, 50_000_000, false, 90_000_000),
            };

            foreach (int mm in new[] { 100, 150, 200, 300 })
            {
                lines.Add(Pipe(mm, UtilityLayer.WaterDistribution, true));
            }

            foreach (int mm in new[] { 400, 600, 800 })
            {
                lines.Add(Pipe(mm, UtilityLayer.WaterBulk, false));
            }

            Lines = lines;

            Facilities = new List<FacilityType>
            {
                new FacilityType { Id = "power.grid_hv", Name = Translations.Mark("National grid connection, 60 kV"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerTransmission,
                    Role = FacilityRole.OutsideConnection, Rating = 600, Capacity = 60_000_000, Size = 60 },
                new FacilityType { Id = "power.grid_mv", Name = Translations.Mark("Distribution feeder connection, 15 kV"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerMediumVoltage,
                    Role = FacilityRole.OutsideConnection, Rating = 150, Capacity = 10_000_000, Size = 12 },
                new FacilityType { Id = "power.substation", Name = Translations.Mark("Substation, 60/15 kV, 2 × 20 MVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerHighVoltage,
                    Role = FacilityRole.Transformer, Rating = 600, LowRating = 150, Capacity = 40_000_000, Size = 50, CostCents = 400_000_000 },
                new FacilityType { Id = "power.transformer", Name = Translations.Mark("Transformer kiosk, 15 kV/400 V, 630 kVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerLowVoltage,
                    Role = FacilityRole.Transformer, Rating = 150, LowRating = 4, Capacity = 630_000, Size = 4, CostCents = 3_500_000 },
                new FacilityType { Id = "power.solar", Name = Translations.Mark("Solar farm, 5 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 150, Capacity = 5_000_000, Output = OutputProfile.Solar, Size = 320, CostCents = 400_000_000 },
                new FacilityType { Id = "power.waste_to_energy", Name = Translations.Mark("Waste-to-energy plant, 10 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 150, Capacity = 10_000_000, Size = 120, CostCents = 9_000_000_000 },
                new FacilityType { Id = "power.small_hydro", Name = Translations.Mark("Small hydro plant, 2 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 150, Capacity = 2_000_000, Output = OutputProfile.RiverFlow, Site = SiteRequirement.FreshWater, Size = 30, CostCents = 600_000_000 },

                new FacilityType { Id = "water.bulk_connection", Name = Translations.Mark("Bulk water connection"), Kind = UtilityKind.Water, Layer = UtilityLayer.WaterBulk,
                    Role = FacilityRole.OutsideConnection, Capacity = 300_000, HeadAboveGroundMm = 50_000, Size = 10 },
                new FacilityType { Id = "water.river_works", Name = Translations.Mark("River intake and treatment works, 200 L/s"), Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.Producer, Capacity = 200_000, Output = OutputProfile.RiverFlow, HeadAboveGroundMm = 60_000, WhPerM3 = 500,
                    Site = SiteRequirement.FreshWater, Size = 120, CostCents = 2_500_000_000 },
                new FacilityType { Id = "water.well", Name = Translations.Mark("Borehole well, 15 L/s"), Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.Producer, Capacity = 15_000, HeadAboveGroundMm = 50_000, WhPerM3 = 600, Size = 10, CostCents = 30_000_000 },
                new FacilityType { Id = "water.desalination", Name = Translations.Mark("Desalination plant, 100 L/s"), Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.Producer, Capacity = 100_000, HeadAboveGroundMm = 60_000, WhPerM3 = 3_500,
                    Site = SiteRequirement.Sea, Size = 100, CostCents = 4_000_000_000 },
                new FacilityType { Id = "water.reservoir", Name = Translations.Mark("Service reservoir, 5 000 m³"), Kind = UtilityKind.Water, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Reservoir, Capacity = 300_000, HeadAboveGroundMm = 5_000, StorageLitres = 5_000_000, Size = 40, CostCents = 250_000_000 },
                new FacilityType { Id = "water.tower", Name = Translations.Mark("Water tower, 1 000 m³"), Kind = UtilityKind.Water, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Reservoir, Capacity = 100_000, HeadAboveGroundMm = 30_000, StorageLitres = 1_000_000, Size = 16, CostCents = 150_000_000 },
                new FacilityType { Id = "water.pump", Name = Translations.Mark("Pumping station, 150 L/s, 60 m"), Kind = UtilityKind.Water, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Pump, Capacity = 150_000, HeadAboveGroundMm = 60_000, WhPerM3 = 235, Size = 12, CostCents = 80_000_000 },

                new FacilityType { Id = "demand.homes", Name = Translations.Mark("Homes (100 households, stand-in)"), Kind = UtilityKind.None, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Consumer, Category = ConsumerCategory.Residential, Units = 100, Floors = 4, Size = 40 },
                new FacilityType { Id = "demand.shops", Name = Translations.Mark("Shops and offices (200 jobs, stand-in)"), Kind = UtilityKind.None, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Consumer, Category = ConsumerCategory.Commercial, Units = 200, Floors = 3, Size = 40 },
                new FacilityType { Id = "demand.industry", Name = Translations.Mark("Industry (100 jobs, stand-in)"), Kind = UtilityKind.None, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Consumer, Category = ConsumerCategory.Industrial, Units = 100, Floors = 1, Size = 60 },
            };
        }

        static LineType Power(string id, string name, UtilityLayer layer, ushort rating, long watts, bool overhead, long centsPerKm) =>
            new LineType { Id = id, Name = name, Kind = UtilityKind.Power, Layer = layer, Rating = rating, Capacity = watts, Overhead = overhead, CostCentsPerKm = centsPerKm };

        static LineType Pipe(int mm, UtilityLayer layer, bool service) => new LineType
        {
            Id = $"water.pipe_{mm}",
            Name = Translations.Mark("Water main, {0} mm"),
            NameArgument = mm,
            Kind = UtilityKind.Water,
            Layer = layer,
            Rating = (ushort)mm,
            Capacity = PipeCapacityMlPerS(mm),
            LossMmPerKmAtCapacity = PipeLossMmPerKm(mm),
            CostCentsPerKm = 4_000_000 + mm * 110_000L,   // about €150k/km at 100 mm, €920k/km at 800 mm
            ServiceConnections = service,
        };

        /// <summary>Capacity of a pipe at the design velocity, millilitres per second.</summary>
        public static long PipeCapacityMlPerS(int diameterMm)
        {
            double d = diameterMm / 1000.0;
            return (long)Math.Round(Math.PI * d * d / 4 * PipeDesignVelocity * 1_000_000);
        }

        /// <summary>Friction head loss per kilometre at capacity (Hazen-Williams), millimetres. Computed once, then integer.</summary>
        public static long PipeLossMmPerKm(int diameterMm)
        {
            double d = diameterMm / 1000.0;
            double q = PipeCapacityMlPerS(diameterMm) / 1_000_000.0;
            double perMetre = 10.67 * Math.Pow(q, 1.852) / (Math.Pow(HazenWilliamsC, 1.852) * Math.Pow(d, 4.87));
            return (long)Math.Round(perMetre * 1000 * 1000);
        }

        public static LineType Line(string id) => Lines.FirstOrDefault(l => l.Id == id);
        public static FacilityType Facility(string id) => Facilities.FirstOrDefault(f => f.Id == id);

        /// <summary>The smallest line of a kind and rating, for road modules that only give a rating.</summary>
        public static LineType ForModule(UtilityKind kind, ushort rating)
        {
            LineType best = null;
            foreach (LineType l in Lines)
            {
                if (l.Kind != kind || l.Overhead)
                {
                    continue;
                }

                if (kind == UtilityKind.Power ? l.Rating == rating : l.Rating >= rating)
                {
                    if (best == null || l.Rating < best.Rating)
                    {
                        best = l;
                    }
                }
            }

            return best;
        }

        /// <summary>Readable voltage of a power rating (units of 100 V).</summary>
        public static string Voltage(ushort rating) => rating >= 10 ? $"{rating / 10.0:0.#} kV" : $"{rating * 100} V";
    }
}
