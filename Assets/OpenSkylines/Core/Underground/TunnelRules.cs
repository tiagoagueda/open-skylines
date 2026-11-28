using System;

namespace OpenSkylines.Core.Underground
{
    /// <summary>
    /// How a tunnel's bores are arranged: everything in one bore, or one bore
    /// per direction joined by cross-passages. Part of the save format.
    /// </summary>
    public enum TunnelLayout : byte
    {
        /// <summary>The game picks: one bore for small roads and lines, twin bores for big or long ones.</summary>
        Auto,

        /// <summary>Every lane or track in one bore.</summary>
        SingleBore,

        /// <summary>One bore per direction, cross-passages between them for escape.</summary>
        TwinBore,
    }

    /// <summary>The outline of a tunnel's inside.</summary>
    public enum TunnelShape : byte
    {
        /// <summary>A round bore lined with segments, from a tunnel boring machine.</summary>
        Circular,

        /// <summary>A rectangular concrete box: cut and cover, and immersed tube elements.</summary>
        Box,

        /// <summary>An arched horseshoe sprayed with concrete: drill and blast in rock.</summary>
        Horseshoe,
    }

    /// <summary>
    /// The engineering and safety rules of tunnels: limits, the spacing of
    /// safety equipment, bore sizing allowances, prices of the fit-out and the
    /// speed limit inside. Defaults follow the EU road tunnel directive
    /// (2004/54/EC) and the rail tunnel TSI (SRT); a ruleset's
    /// <c>tunnels</c> table may replace any of them. Lengths in metres, money
    /// in euro cents, power in kilowatts.
    /// </summary>
    public sealed class TunnelRules
    {
        static TunnelRules s_Current;

        /// <summary>The rules of the game in progress; the defaults until a ruleset sets them. Never null.</summary>
        public static TunnelRules Current
        {
            get => s_Current ??= new TunnelRules();
            set => s_Current = value;
        }

        // ---- limits -------------------------------------------------------

        /// <summary>Steepest grade of a road inside a tunnel (the directive allows 5 %, more only where nothing else fits).</summary>
        public float RoadMaxGrade = 0.05f;

        /// <summary>Longest road tunnel that can be built at all.</summary>
        public float RoadMaxLength = 25_000f;

        /// <summary>Longest road tunnel carrying traffic both ways in one bore; longer ones need twin bores.</summary>
        public float SingleBoreTwoWayMaxLength = 10_000f;

        /// <summary>Lanes each way above which a road always gets twin bores.</summary>
        public int SingleBoreMaxLanesEachWay = 1;

        /// <summary>Rail tunnels longer than this get twin single-track bores when the layout is left to the game.</summary>
        public float RailTwinBoreFrom = 15_000f;

        // ---- safety and equipment ----------------------------------------

        /// <summary>Tunnels at least this long are lit inside, day and night; shorter ones only at the portals' shade.</summary>
        public float LightingFrom = 100f;

        /// <summary>Tunnels at least this long need mechanical ventilation (jet fans).</summary>
        public float MechanicalVentilationFrom = 500f;

        /// <summary>Distance between pairs of jet fans along a ventilated bore.</summary>
        public float JetFanSpacing = 120f;

        /// <summary>Longest stretch ventilated from the portals alone; longer tunnels need shafts.</summary>
        public float VentilationShaftFrom = 4_000f;

        /// <summary>Distance between ventilation shafts.</summary>
        public float VentilationShaftSpacing = 3_000f;

        /// <summary>Tunnels at least this long need emergency exits.</summary>
        public float EmergencyExitsFrom = 500f;

        /// <summary>Most distance between emergency exits (cross-passages, or exits to the surface or to an escape gallery).</summary>
        public float EmergencyExitSpacing = 500f;

        /// <summary>Distance between emergency stations (telephone, two extinguishers).</summary>
        public float EmergencyStationSpacing = 150f;

        /// <summary>Two-way tunnels at least this long without a hard shoulder need emergency lay-bys, this far apart.</summary>
        public float LayByFrom = 1_500f;
        public float LayBySpacing = 1_000f;

        /// <summary>Ground left between twin bores, in outside diameters, per ground class (soil, soft rock, hard rock).</summary>
        public float[] PillarDiameters = { 1.0f, 0.75f, 0.5f };

        /// <summary>Least ground over an immersed tube's roof on the river or sea bed (backfill and rock armour).</summary>
        public float ImmersedTubeCover = 1.5f;

        /// <summary>Least rock over a tunnel blasted under water.</summary>
        public float SubseaRockCover = 25f;

        // ---- sizing allowances -------------------------------------------

        /// <summary>Walkway beside the carriageway or track, and the headroom over it.</summary>
        public float WalkwayWidth = 1.0f;
        public float WalkwayHeadroom = 2.25f;

        /// <summary>Space over the clear height for lights, signs and cables; jet fans need more where fitted.</summary>
        public float EquipmentSpace = 0.5f;
        public float JetFanSpace = 1.2f;

        /// <summary>Hard strip each side of the carriageway in a road tunnel.</summary>
        public float RoadEdgeStrip = 0.5f;

        /// <summary>Contact wire may run this much lower in a tunnel than in the open (rigid overhead conductor rail).</summary>
        public float OverheadReductionInTunnel = 0.4f;

        /// <summary>Depth of the track slab or road deck below the running surface.</summary>
        public float RailTrackBed = 0.7f;
        public float RoadDeck = 0.5f;

        /// <summary>
        /// Least free cross-section of a rail tunnel above the rails for the air
        /// pushed by trains, by design speed: rows of (km/h, single-track m²,
        /// double-track m²), interpolated.
        /// </summary>
        public float[,] RailFreeArea =
        {
            { 120f, 0f, 0f },
            { 160f, 28f, 50f },
            { 200f, 35f, 65f },
            { 250f, 42f, 75f },
            { 300f, 55f, 90f },
            { 350f, 70f, 110f },
        };

        // ---- prices and running -------------------------------------------

        /// <summary>Fit-out of every metre of bore: lighting, drainage, cables, fire main, signs.</summary>
        public long FitOutPerMetreCents = 400_000;

        /// <summary>One pair of jet fans, installed.</summary>
        public long JetFanPairCents = 25_000_000;

        /// <summary>A ventilation shaft: the head building, plus each metre of depth.</summary>
        public long ShaftHeadCents = 300_000_000;
        public long ShaftPerMetreDeepCents = 3_000_000;

        /// <summary>A cross-passage between twin bores, for each metre of its length.</summary>
        public long CrossPassagePerMetreCents = 6_000_000;

        /// <summary>An exit stair shaft to the surface, plus each metre of depth (single bores on land).</summary>
        public long ExitShaftCents = 80_000_000;
        public long ExitShaftPerMetreDeepCents = 2_000_000;

        /// <summary>A parallel escape gallery, a metre (single bores under water or too deep for stairs).</summary>
        public long EscapeGalleryPerMetreCents = 2_500_000;

        /// <summary>Exits deeper than this are not stairs to the surface; the single bore gets an escape gallery instead.</summary>
        public float ExitShaftMaxDepth = 30f;

        /// <summary>An emergency lay-by.</summary>
        public long LayByCents = 150_000_000;

        /// <summary>A portal: headwall, wing walls, the sun screens of the lighting threshold, and its control building.</summary>
        public long PortalCents = 250_000_000;

        /// <summary>Upkeep of a metre of bore a year (inspection, cleaning, lamps), before energy.</summary>
        public long UpkeepPerMetreYearCents = 15_000;

        /// <summary>Lighting power: inside, per metre of bore; and the bright threshold zone at each portal.</summary>
        public float LightingKwPerMetre = 0.05f;
        public float ThresholdZoneKw = 120f;

        /// <summary>Power of one pair of jet fans and of a shaft's fans while running.</summary>
        public float JetFanPairKw = 60f;
        public float ShaftFansKw = 600f;

        /// <summary>Share of the time the ventilation runs, in basis points (traffic peaks, fires, tests).</summary>
        public int VentilationDutyBp = 1_500;

        // ---- traffic -------------------------------------------------------

        /// <summary>Highest speed in a road tunnel, by kind of tunnel, in km/h: one-way bores, two-way bores.</summary>
        public int OneWaySpeedLimitKmh = 100;
        public int TwoWaySpeedLimitKmh = 80;

        /// <summary>Lane changes are not allowed in road tunnels (solid lines).</summary>
        public bool NoLaneChanges = true;

        /// <summary>Gap drivers keep in a tunnel, as a share of the open-road gap, in basis points (they keep further apart).</summary>
        public int HeadwayBp = 12_000;

        // ---- dangerous goods, fires and maintenance (issue #235) -----------

        /// <summary>
        /// The dangerous-goods category (ADR 1.9.5, <see cref="TunnelDangerousGoods"/>) of a road
        /// tunnel that has none of its own: under water; from <see cref="AdrVeryLongFrom"/>; from
        /// <see cref="AdrLongFrom"/>; shorter.
        /// </summary>
        public TunnelAdr AdrUnderWater = TunnelAdr.E;
        public float AdrVeryLongFrom = 5_000f;
        public TunnelAdr AdrVeryLong = TunnelAdr.D;
        public float AdrLongFrom = 1_000f;
        public TunnelAdr AdrLong = TunnelAdr.C;
        public TunnelAdr AdrShort = TunnelAdr.A;

        /// <summary>Fires a hundred million vehicle-kilometres in road tunnels: of cars and vans, and of lorries and buses (PIARC: 1 to 2, and about 8).</summary>
        public double CarFiresPer100MVehicleKm = 1.5;
        public double LorryFiresPer100MVehicleKm = 8.0;

        /// <summary>Of lorry fires, the share that become major, basis points: in tunnels open to goods that burn fiercely (A to C), and in those closed to them (D, E).</summary>
        public int MajorFireShareBp = 300;
        public int MajorFireShareRestrictedBp = 100;

        /// <summary>Hours a car fire and a small lorry fire close the tunnel (putting it out, clearing, cleaning, checks).</summary>
        public float CarFireClosureHours = 2f;
        public float LorryFireClosureHours = 8f;

        /// <summary>Lining a major fire damages in a ventilated tunnel, metres (twice that without jet fans).</summary>
        public float MajorFireDamage = 200f;

        /// <summary>Repairs after a major fire: days to set up, days a metre of damaged lining, and the price a metre (lining, equipment, clean-up).</summary>
        public int MajorFireRepairDays = 30;
        public float MajorFireRepairDaysPerMetre = 0.2f;
        public long MajorFireRepairPerMetreCents = 3_000_000;

        /// <summary>Days between a tunnel's maintenance closures (cleaning, tests, inspection); 0 for none.</summary>
        public int MaintenanceIntervalDays = 365;

        /// <summary>Days a maintenance closure takes a kilometre of tunnel (at least one).</summary>
        public float MaintenanceDaysPerKm = 1f;

        /// <summary>The rail free area needed at a design speed, single or double track, interpolated in <see cref="RailFreeArea"/>.</summary>
        public float FreeAreaFor(float speedKmh, int tracks)
        {
            int col = tracks >= 2 ? 2 : 1;
            int rows = RailFreeArea.GetLength(0);
            if (rows == 0 || speedKmh <= RailFreeArea[0, 0])
            {
                return rows == 0 ? 0f : RailFreeArea[0, col];
            }

            for (int r = 1; r < rows; r++)
            {
                if (speedKmh <= RailFreeArea[r, 0])
                {
                    float t = (speedKmh - RailFreeArea[r - 1, 0]) / (RailFreeArea[r, 0] - RailFreeArea[r - 1, 0]);
                    return RailFreeArea[r - 1, col] + t * (RailFreeArea[r, col] - RailFreeArea[r - 1, col]);
                }
            }

            return RailFreeArea[rows - 1, col];
        }

        public float PillarFor(DigClass ground) =>
            PillarDiameters[Math.Min(PillarDiameters.Length - 1, (int)ground)];

        public TunnelRules Clone()
        {
            var copy = (TunnelRules)MemberwiseClone();
            copy.PillarDiameters = (float[])PillarDiameters.Clone();
            copy.RailFreeArea = (float[,])RailFreeArea.Clone();
            return copy;
        }
    }
}
