using System;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>What a flood damages, which sets its depth-damage curve and what a square metre of it is worth.</summary>
    public enum DamageUse : byte
    {
        Homes,
        /// <summary>Shops and offices.</summary>
        Commercial,
        Industry,
        /// <summary>Schools, clinics, the town hall: the city repairs them.</summary>
        Public,
        /// <summary>A street's carriageway and pavements: the city repairs them.</summary>
        Road,
    }

    /// <summary>
    /// The flood damage on one building or street over one flood and its
    /// repair: the deepest water charged for so far, so a flood that rises
    /// again costs only what the deeper water adds, and when the repair ends.
    /// </summary>
    public struct FloodDamageRecord
    {
        /// <summary>The deepest water charged for in this flood, millimetres (inside the building, or on the street).</summary>
        public int ChargedDepthMm;

        /// <summary>Share of the most a flood could do to it reached so far, thousandths.</summary>
        public int DamagePermille;

        /// <summary>What this flood has cost so far, cents (vehicles included).</summary>
        public long ChargedCents;

        /// <summary>When the repair ends; counted from when the water went down, and pushed on while it stands.</summary>
        public long RepairUntilMs;

        /// <summary>Whether water stood in it (or on it) at the last step.</summary>
        public bool Wet;

        /// <summary>Whether the cars in its basement car park have been charged for in this flood.</summary>
        public bool VehiclesCharged;
    }

    /// <summary>What one step of a flood charged.</summary>
    public struct FloodCharge
    {
        /// <summary>The building or the street, cents.</summary>
        public long DamageCents;

        /// <summary>Cars flooded in its basement car park, cents.</summary>
        public long VehicleCents;

        /// <summary>Cars written off or repaired.</summary>
        public int Vehicles;

        public readonly long TotalCents => DamageCents + VehicleCents;
    }

    /// <summary>
    /// Flood damage by depth and use (issue #241), after the European
    /// depth-damage functions of the Joint Research Centre (Huizinga, de
    /// Moel and Szewczyk, 2017): the share of the most a flood could do to a
    /// building or a street grows with the water's depth, quickly at first
    /// (a few centimetres ruin floors, walls, wiring and what stands on the
    /// floor), then more slowly. The most is a cost per square metre of the
    /// building's footprint (structure and contents) or of the street.
    ///
    /// <list type="bullet">
    /// <item>Water gets into a building when it stands above the doorstep
    /// (<see cref="DoorstepMm"/> over the ground floor), and never deeper
    /// than on the street outside; rain getting in through a roof whose drain
    /// cannot take it wets it as <see cref="RainInMm"/> of water. Water in the
    /// building floods its basement car park: half its bays hold a car, each
    /// costing <see cref="CarCents"/>.</item>
    /// <item>Streets are damaged from <see cref="RoadDamageFromMm"/>
    /// (washed-out surfaces, silt and debris, flooded gullies).</item>
    /// <item>A flood is charged once, by the deepest water it reached: a
    /// deeper rise later in the same flood costs the difference. The repair
    /// takes days by the damage (<see cref="RepairMs"/>), counted from when
    /// the water goes down; after it, the next flood is a new one.</item>
    /// </list>
    ///
    /// The same curves suit water from below (#234: basements and tunnels
    /// flooded by groundwater) when that charges damage; integer only, so
    /// every machine charges the same.
    /// </summary>
    public static class FloodDamage
    {
        /// <summary>Height of a ground floor's doorstep over the street, millimetres: lower water stays outside.</summary>
        public const int DoorstepMm = 150;

        /// <summary>Water a building's rooms take when rain gets in through a roof with no drain, millimetres.</summary>
        public const int RainInMm = 20;

        /// <summary>Water a street takes without damage (it only needs sweeping), millimetres.</summary>
        public const int RoadDamageFromMm = 100;

        /// <summary>A car flooded in a basement car park, cents (repairs or a write-off, on average).</summary>
        public const long CarCents = 5_000_00;

        /// <summary>Days a building's repair takes at the least and the most damage; streets'.</summary>
        public const int BuildingRepairMinDays = 3, BuildingRepairMaxDays = 180, RoadRepairMinDays = 1, RoadRepairMaxDays = 30;

        const long MsPerDay = 24L * 3600 * 1000;

        // Depth (mm) against share of the most damage (thousandths), from the JRC curves for Europe.
        static readonly int[,] HomesCurve = { { 0, 0 }, { 500, 250 }, { 1000, 400 }, { 1500, 500 }, { 2000, 600 }, { 3000, 750 }, { 4000, 850 }, { 5000, 950 }, { 6000, 1000 } };
        static readonly int[,] CommercialCurve = { { 0, 0 }, { 500, 150 }, { 1000, 300 }, { 1500, 450 }, { 2000, 550 }, { 3000, 750 }, { 4000, 900 }, { 5000, 1000 } };
        static readonly int[,] IndustryCurve = { { 0, 0 }, { 500, 150 }, { 1000, 270 }, { 1500, 400 }, { 2000, 520 }, { 3000, 700 }, { 4000, 850 }, { 5000, 1000 } };
        static readonly int[,] RoadCurve = { { 0, 0 }, { 500, 250 }, { 1000, 420 }, { 1500, 550 }, { 2000, 650 }, { 3000, 800 }, { 4000, 900 }, { 5000, 1000 } };

        /// <summary>The most a flood can do to a square metre, cents: of footprint (structure and contents), or of street.</summary>
        public static long MaxCentsPerM2(DamageUse use) => use switch
        {
            DamageUse.Homes => 450_00,
            DamageUse.Commercial => 500_00,
            DamageUse.Industry => 350_00,
            DamageUse.Public => 550_00,
            _ => 30_00,
        };

        /// <summary>Share of the most damage water this deep does, thousandths (straight between the curve's points).</summary>
        public static int Permille(DamageUse use, long depthMm)
        {
            if (depthMm <= 0)
            {
                return 0;
            }

            int[,] curve = use switch
            {
                DamageUse.Homes => HomesCurve,
                DamageUse.Industry => IndustryCurve,
                DamageUse.Road => RoadCurve,
                _ => CommercialCurve,   // public buildings are built and fitted like offices
            };

            int last = curve.GetLength(0) - 1;
            if (depthMm >= curve[last, 0])
            {
                return curve[last, 1];
            }

            int i = 1;
            while (curve[i, 0] < depthMm)
            {
                i++;
            }

            long d0 = curve[i - 1, 0], d1 = curve[i, 0], p0 = curve[i - 1, 1], p1 = curve[i, 1];
            return (int)(p0 + (p1 - p0) * (depthMm - d0) / (d1 - d0));
        }

        /// <summary>What water this deep does to <paramref name="areaM2"/> of a building's footprint or of a street, cents.</summary>
        public static long CostCents(DamageUse use, long areaM2, long depthMm) =>
            Math.Max(0, areaM2) * MaxCentsPerM2(use) * Permille(use, depthMm) / 1000;

        /// <summary>How long the repair takes after the water goes down, by the damage (thousandths), milliseconds.</summary>
        public static long RepairMs(DamageUse use, int damagePermille)
        {
            int p = Math.Clamp(damagePermille, 0, 1000);
            long days = use == DamageUse.Road
                ? RoadRepairMinDays + (RoadRepairMaxDays - RoadRepairMinDays) * p / 1000
                : BuildingRepairMinDays + (BuildingRepairMaxDays - BuildingRepairMinDays) * p / 1000;
            return days * MsPerDay;
        }

        /// <summary>
        /// Water inside a building, millimetres: the street's water surface
        /// (<paramref name="streetGroundMm"/> plus <paramref name="streetDepthMm"/>)
        /// over its ground floor (<paramref name="floorMm"/>) and doorstep, never
        /// deeper than the water on the street; at least <see cref="RainInMm"/>
        /// when rain gets in through the roof.
        /// </summary>
        public static long InsideDepthMm(long streetGroundMm, long streetDepthMm, long floorMm, bool rainGetsIn)
        {
            long fromStreet = streetDepthMm <= 0 ? 0 : Math.Clamp(streetGroundMm + streetDepthMm - floorMm - DoorstepMm, 0, streetDepthMm);
            return Math.Max(fromStreet, rainGetsIn ? RainInMm : 0);
        }

        /// <summary>Cars standing in a basement car park of this many bays (half of them, rounded up).</summary>
        public static int CarsIn(int basementBays) => basementBays <= 0 ? 0 : (basementBays + 1) / 2;

        /// <summary>
        /// One step of a flood on a building or a street: charges what water
        /// <paramref name="depthMm"/> deep adds to what this flood was already
        /// charged, floods the basement car park the first time the street's
        /// water gets in (<paramref name="streetWaterIn"/>), pushes the end of
        /// the repair on while the water stands, and forgets the flood once it
        /// is gone and repaired (the record goes back to default).
        /// <paramref name="savedPermille"/> is the share of the building's
        /// damage its people saved, warned in time (a coastal flood's
        /// forecast, issue #345): what they moved upstairs or out.
        /// </summary>
        public static FloodCharge Step(ref FloodDamageRecord r, DamageUse use, long areaM2, long depthMm, long nowMs,
            int basementBays = 0, bool streetWaterIn = false, int savedPermille = 0)
        {
            var charge = new FloodCharge();
            long depth = use == DamageUse.Road && depthMm < RoadDamageFromMm ? 0 : Math.Max(0, depthMm);
            if (depth > r.ChargedDepthMm)
            {
                charge.DamageCents = CostCents(use, areaM2, depth) - CostCents(use, areaM2, r.ChargedDepthMm);
                if (savedPermille > 0 && use != DamageUse.Road) charge.DamageCents = charge.DamageCents * (1000 - Math.Min(1000, savedPermille)) / 1000;
                r.ChargedDepthMm = (int)Math.Min(int.MaxValue, depth);
                r.DamagePermille = Permille(use, depth);
            }

            if (streetWaterIn && depth > 0 && !r.VehiclesCharged && use != DamageUse.Road)
            {
                charge.Vehicles = CarsIn(basementBays);
                charge.VehicleCents = charge.Vehicles * CarCents;
                r.VehiclesCharged = true;
            }

            r.ChargedCents += charge.TotalCents;
            r.Wet = depth > 0;
            if (r.Wet)
            {
                r.RepairUntilMs = Math.Max(r.RepairUntilMs, nowMs + RepairMs(use, r.DamagePermille));
            }

            if (!Keep(r, nowMs))
            {
                r = default;
            }

            return charge;
        }

        /// <summary>Whether a record still matters: water stands, or its repair is under way.</summary>
        public static bool Keep(in FloodDamageRecord r, long nowMs) => r.Wet || (r.ChargedDepthMm > 0 && nowMs < r.RepairUntilMs);

        /// <summary>Whether it is being repaired (or still under water) after a damaging flood.</summary>
        public static bool Repairing(in FloodDamageRecord r, long nowMs) => r.ChargedDepthMm > 0 && (r.Wet || nowMs < r.RepairUntilMs);
    }
}
