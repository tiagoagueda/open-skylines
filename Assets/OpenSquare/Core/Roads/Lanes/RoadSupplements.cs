using System.Collections.Generic;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Transport;

namespace OpenSquare.Core.Roads.Lanes
{
    /// <summary>
    /// Things a road can have on top of its preset, each switched on or off with
    /// one pictogram: utility lines under it, kerbside parking, cycle and bus lanes,
    /// pavement widths, trees, tram track, trolleybus wires and noise walls. Part of the save
    /// format of player settings (the road tool remembers them): append only.
    /// </summary>
    public enum RoadSupplement : byte
    {
        WaterMain,
        GasMain,
        Fibre,
        LowVoltage,
        MediumVoltage,
        Sewer,
        StormDrain,
        DistrictHeating,
        KerbParking,
        BikeLanes,
        BusLanes,
        WideSidewalks,
        NarrowSidewalks,
        Trees,
        TramTracks,
        TrolleybusWires,
        /// <summary>Telephone cables (copper pairs) in ducts under the pavement.</summary>
        Telephone,
        /// <summary>Cable television (coax) under the pavement.</summary>
        CableTv,
        /// <summary>Noise walls along both edges (issue #111).</summary>
        NoiseWalls,
    }

    /// <summary>
    /// The road supplements: what each one changes in a cross-section, whether a
    /// cross-section has it, and its pictogram. Every change goes through
    /// <see cref="CrossSectionEdits"/>, so a supplement is the same edit the
    /// lane editor and the <c>road</c> console command make.
    /// </summary>
    public static class RoadSupplements
    {
        /// <summary>Pavement width of <see cref="RoadSupplement.WideSidewalks"/>, in metres.</summary>
        public const float WideSidewalk = 4.5f;

        /// <summary>Pavement width of <see cref="RoadSupplement.NarrowSidewalks"/>, in metres.</summary>
        public const float NarrowSidewalk = 1.5f;

        /// <summary>The usual pavement width the two options above go back to, in metres.</summary>
        public const float StandardSidewalk = 2.5f;

        public static readonly RoadSupplement[] All = (RoadSupplement[])System.Enum.GetValues(typeof(RoadSupplement));

        /// <summary>Utility supplements, in the order the HUD shows them.</summary>
        public static readonly RoadSupplement[] Utilities =
        {
            RoadSupplement.WaterMain, RoadSupplement.Sewer, RoadSupplement.StormDrain, RoadSupplement.LowVoltage,
            RoadSupplement.MediumVoltage, RoadSupplement.GasMain, RoadSupplement.Fibre, RoadSupplement.Telephone,
            RoadSupplement.CableTv, RoadSupplement.DistrictHeating,
        };

        /// <summary>Surface supplements (lanes, pavements, trees, wires), in the order the HUD shows them.</summary>
        public static readonly RoadSupplement[] Street =
        {
            RoadSupplement.KerbParking, RoadSupplement.BikeLanes, RoadSupplement.BusLanes, RoadSupplement.WideSidewalks,
            RoadSupplement.NarrowSidewalks, RoadSupplement.Trees, RoadSupplement.TramTracks, RoadSupplement.TrolleybusWires,
            RoadSupplement.NoiseWalls,
        };

        /// <summary>The utility line of a supplement and its usual size (see <see cref="UndergroundModule.Rating"/>), or None.</summary>
        public static (UtilityKind kind, ushort rating) Module(RoadSupplement supplement) => supplement switch
        {
            RoadSupplement.WaterMain => (UtilityKind.Water, 150),          // 150 mm distribution main
            RoadSupplement.GasMain => (UtilityKind.Gas, 110),              // 110 mm polyethylene, medium pressure
            RoadSupplement.Fibre => (UtilityKind.Fibre, 1),                // one duct bank
            RoadSupplement.Telephone => (UtilityKind.Copper, 100),         // a 100-pair cable
            RoadSupplement.CableTv => (UtilityKind.Coax, 500),             // street distribution cable
            RoadSupplement.LowVoltage => (UtilityKind.Power, 4),           // 400 V
            RoadSupplement.MediumVoltage => (UtilityKind.Power, 150),      // 15 kV
            RoadSupplement.Sewer => (UtilityKind.Sewage, 300),             // 300 mm sewer
            RoadSupplement.StormDrain => (UtilityKind.Storm, 400),         // 400 mm storm drain
            RoadSupplement.DistrictHeating => (UtilityKind.Heating, 200),  // 200 mm flow and return pair
            _ => (UtilityKind.None, 0),
        };

        /// <summary>Whether the cross-section has the supplement.</summary>
        public static bool Has(CrossSection section, RoadSupplement supplement)
        {
            (UtilityKind kind, ushort rating) = Module(supplement);
            if (kind != UtilityKind.None)
            {
                foreach (UndergroundModule m in section.Modules)
                {
                    // Low and medium voltage share the power kind: tell them apart by voltage (1 kV and up is medium).
                    if (m.Kind == kind && (kind != UtilityKind.Power || (m.Rating >= 10) == (rating >= 10)))
                    {
                        return true;
                    }
                }

                return false;
            }

            return supplement switch
            {
                RoadSupplement.KerbParking => section.Has(LaneType.Parking),
                RoadSupplement.BikeLanes => section.Has(LaneType.Biking),
                RoadSupplement.BusLanes => section.Has(LaneType.Bus),
                RoadSupplement.WideSidewalks => SidewalkWidth(section) >= WideSidewalk - 0.01f,
                RoadSupplement.NarrowSidewalks => SidewalkWidth(section) is float w && w > 0f && w <= NarrowSidewalk + 0.01f,
                RoadSupplement.Trees => section.Has(LaneType.Planting) || HasPlantedMedian(section),
                RoadSupplement.TramTracks => section.Has(LaneType.LightRail),
                RoadSupplement.TrolleybusWires => (section.Overhead & OverheadWires.Trolleybus) != 0,
                RoadSupplement.NoiseWalls => section.NoiseWalls != NoiseWallSides.None,
                _ => false,
            };
        }

        /// <summary>Whether this is a street with tram lines in it (not track of its own): the Roads menu then offers the tram gauge (#612).</summary>
        public static bool HasTramLines(CrossSection section) =>
            section != null && section.Network == TrackNetwork.Road && section.Has(LaneType.LightRail);

        /// <summary>The gauge of a street's tram lines, millimetres (a section that names none is standard gauge, 1435).</summary>
        public static int TramGaugeMm(CrossSection section) =>
            section != null && section.TrackGaugeMm > 0 ? section.TrackGaugeMm : 1435;

        /// <summary>The street with its tram lines in this gauge; a street without tram lines is returned as it is.</summary>
        public static CrossSection WithTramGauge(CrossSection section, int gaugeMm) =>
            HasTramLines(section) ? section.WithTrackGauge(gaugeMm) : section;

        /// <summary>Whether the supplement makes sense on this road (no bus lane on a footway, no pavement width without pavements).</summary>
        public static bool AppliesTo(CrossSection section, RoadSupplement supplement)
        {
            bool vehicles = section.Has(LaneType.Driving) || section.Has(LaneType.Bus);
            return supplement switch
            {
                RoadSupplement.KerbParking or RoadSupplement.BikeLanes or RoadSupplement.BusLanes or
                    RoadSupplement.TramTracks or RoadSupplement.TrolleybusWires => vehicles && section.Class != RoadClass.Motorway,
                RoadSupplement.WideSidewalks or RoadSupplement.NarrowSidewalks => section.Has(LaneType.Sidewalk),
                _ => true,
            };
        }

        /// <summary>The cross-section with the supplement switched on or off. Unchanged when it does not apply.</summary>
        public static CrossSection Apply(CrossSection section, RoadSupplement supplement, bool on)
        {
            if (on && !AppliesTo(section, supplement))
            {
                return section.Clone();
            }

            (UtilityKind kind, ushort rating) = Module(supplement);
            if (kind == UtilityKind.Power)
            {
                // Two power supplements share one kind: keep the other voltage when switching one off.
                bool other = Has(section, supplement == RoadSupplement.LowVoltage ? RoadSupplement.MediumVoltage : RoadSupplement.LowVoltage);
                if (on)
                {
                    return section.WithModule(kind, true, rating).WithExtraPower(other ? OtherVoltage(supplement) : (ushort)0);
                }

                return other ? section.WithModule(kind, true, OtherVoltage(supplement)) : section.WithModule(kind, false);
            }

            if (kind != UtilityKind.None)
            {
                return section.WithModule(kind, on, rating);
            }

            return supplement switch
            {
                RoadSupplement.KerbParking => section.WithParking(RoadSide.Both, on),
                RoadSupplement.BikeLanes => section.WithBikeLanes(RoadSide.Both, on),
                RoadSupplement.BusLanes => section.WithBusLanes(RoadSide.Both, on),
                RoadSupplement.WideSidewalks => section.WithSidewalks(RoadSide.Both, true).WithSidewalkWidth(on ? WideSidewalk : StandardSidewalk),
                RoadSupplement.NarrowSidewalks => section.WithSidewalks(RoadSide.Both, true).WithSidewalkWidth(on ? NarrowSidewalk : StandardSidewalk),
                RoadSupplement.Trees => WithTrees(section, on),
                RoadSupplement.TramTracks => section.WithTramTracks(on),
                RoadSupplement.TrolleybusWires => section.WithOverhead(OverheadWires.Trolleybus, on),
                RoadSupplement.NoiseWalls => section.WithNoiseWalls(RoadSide.Both, on),
                _ => section.Clone(),
            };
        }

        /// <summary>Flips the supplement: on if the road lacks it, off if it has it.</summary>
        public static CrossSection Toggle(CrossSection section, RoadSupplement supplement) =>
            Apply(section, supplement, !Has(section, supplement));

        static ushort OtherVoltage(RoadSupplement supplement) =>
            Module(supplement == RoadSupplement.LowVoltage ? RoadSupplement.MediumVoltage : RoadSupplement.LowVoltage).rating;

        /// <summary>
        /// A second power line beside the first (low and medium voltage both under one
        /// road), half a metre further out. Rating 0 adds nothing.
        /// </summary>
        public static CrossSection WithExtraPower(this CrossSection section, ushort rating)
        {
            if (rating == 0)
            {
                return section;
            }

            CrossSection copy = section.Clone();
            int first = copy.Modules.FindIndex(m => m.Kind == UtilityKind.Power);
            UndergroundModule extra = copy.Modules[first];
            extra.Rating = rating;
            float outward = extra.Offset >= 0f ? 0.5f : -0.5f;
            extra.Offset = System.Math.Clamp(extra.Offset + outward, -copy.HalfWidth + 0.2f, copy.HalfWidth - 0.2f);
            if (System.Math.Abs(extra.Offset - copy.Modules[first].Offset) < 0.1f)
            {
                extra.Offset -= outward;
            }

            copy.Modules.Add(extra);
            return copy;
        }

        /// <summary>A tree verge inside each pavement, or none.</summary>
        static CrossSection WithTrees(CrossSection section, bool on)
        {
            CrossSection copy = section.Clone();
            if (!on)
            {
                copy.Lanes.RemoveAll(l => l.Type == LaneType.Planting);
                return copy.WithMedian(false).WithMedianIfItHadOne(section);
            }

            if (copy.Has(LaneType.Planting))
            {
                return copy;
            }

            // Just inside the outermost pavement on each side; roads without pavements get none.
            for (int pass = 0; pass < 2; pass++)
            {
                bool right = pass == 1;
                int edge = right ? copy.Lanes.Count - 1 : 0;
                if (copy.Lanes.Count > 0 && copy.Lanes[edge].Type == LaneType.Sidewalk)
                {
                    copy.Lanes.Insert(right ? edge : 1, new LaneSpec(LaneType.Planting, LaneDirection.Both));
                }
            }

            return copy;
        }

        /// <summary>Taking trees off leaves a hard (concrete) median where the road had a planted one.</summary>
        static CrossSection WithMedianIfItHadOne(this CrossSection section, CrossSection before)
        {
            int median = before.Lanes.FindIndex(l => l.Type == LaneType.Median);
            return median < 0 ? section : section.WithMedian(true, before.Lanes[median].Width, trees: false);
        }

        static bool HasPlantedMedian(CrossSection section) =>
            section.Lanes.Exists(l => l.Type == LaneType.Median && l.Surface == Surface.Grass);

        /// <summary>Width of the outermost pavement, 0 when there is none.</summary>
        static float SidewalkWidth(CrossSection section)
        {
            foreach (LaneSpec lane in section.Lanes)
            {
                if (lane.Type == LaneType.Sidewalk)
                {
                    return lane.Width;
                }
            }

            return 0f;
        }

        /// <summary>Lucide pictogram of a supplement.</summary>
        public static string Icon(RoadSupplement supplement) => supplement switch
        {
            RoadSupplement.WaterMain => "droplet",
            RoadSupplement.GasMain => "flame",
            RoadSupplement.Fibre => "cable",
            RoadSupplement.Telephone => "phone",
            RoadSupplement.CableTv => "tv",
            RoadSupplement.LowVoltage => "plug",
            RoadSupplement.MediumVoltage => "zap",
            RoadSupplement.Sewer => "waves",
            RoadSupplement.StormDrain => "cloud-rain",
            RoadSupplement.DistrictHeating => "heater",
            RoadSupplement.KerbParking => "square-parking",
            RoadSupplement.BikeLanes => "bike",
            RoadSupplement.BusLanes => "bus-front",
            RoadSupplement.WideSidewalks => "unfold-horizontal",
            RoadSupplement.NarrowSidewalks => "fold-horizontal",
            RoadSupplement.Trees => "trees",
            RoadSupplement.TramTracks => "tram-front",
            RoadSupplement.TrolleybusWires => "cable-car",
            RoadSupplement.NoiseWalls => "brick-wall",
            _ => "plus",
        };

        /// <summary>English name for tooltips (translated by the UI).</summary>
        public static string Name(RoadSupplement supplement) => supplement switch
        {
            RoadSupplement.WaterMain => Translations.Mark("Water main"),
            RoadSupplement.GasMain => Translations.Mark("Gas main"),
            RoadSupplement.Fibre => Translations.Mark("Fibre optic ducts"),
            RoadSupplement.Telephone => Translations.Mark("Telephone cables"),
            RoadSupplement.CableTv => Translations.Mark("Cable television"),
            RoadSupplement.LowVoltage => Translations.Mark("Low-voltage cable"),
            RoadSupplement.MediumVoltage => Translations.Mark("Medium-voltage cable"),
            RoadSupplement.Sewer => Translations.Mark("Sewer"),
            RoadSupplement.StormDrain => Translations.Mark("Storm drain"),
            RoadSupplement.DistrictHeating => Translations.Mark("District heating"),
            RoadSupplement.KerbParking => Translations.Mark("Kerbside parking"),
            RoadSupplement.BikeLanes => Translations.Mark("Cycle lanes"),
            RoadSupplement.BusLanes => Translations.Mark("Bus lanes"),
            RoadSupplement.WideSidewalks => Translations.Mark("Wide pavements"),
            RoadSupplement.NarrowSidewalks => Translations.Mark("Narrow pavements"),
            RoadSupplement.Trees => Translations.Mark("Street trees"),
            RoadSupplement.TramTracks => Translations.Mark("Tram tracks"),
            RoadSupplement.TrolleybusWires => Translations.Mark("Trolleybus wires"),
            RoadSupplement.NoiseWalls => Translations.Mark("Noise walls"),
            _ => supplement.ToString(),
        };

        /// <summary>Parses a console name such as "water", "bus" or "tram"; false when unknown.</summary>
        public static bool TryParse(string text, out RoadSupplement supplement)
        {
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "water": supplement = RoadSupplement.WaterMain; return true;
                case "gas": supplement = RoadSupplement.GasMain; return true;
                case "fibre": case "fiber": supplement = RoadSupplement.Fibre; return true;
                case "telephone": case "phone": case "copper": supplement = RoadSupplement.Telephone; return true;
                case "cable-tv": case "cabletv": case "coax": supplement = RoadSupplement.CableTv; return true;
                case "lv": case "low-voltage": case "power": supplement = RoadSupplement.LowVoltage; return true;
                case "mv": case "medium-voltage": supplement = RoadSupplement.MediumVoltage; return true;
                case "sewer": case "sewage": supplement = RoadSupplement.Sewer; return true;
                case "storm": case "drain": case "drainage": supplement = RoadSupplement.StormDrain; return true;
                case "heating": supplement = RoadSupplement.DistrictHeating; return true;
                case "parking": supplement = RoadSupplement.KerbParking; return true;
                case "bike": case "bikes": case "cycle": supplement = RoadSupplement.BikeLanes; return true;
                case "bus": supplement = RoadSupplement.BusLanes; return true;
                case "wide": case "wide-pavements": supplement = RoadSupplement.WideSidewalks; return true;
                case "narrow-pavements": supplement = RoadSupplement.NarrowSidewalks; return true;
                case "trees": supplement = RoadSupplement.Trees; return true;
                case "tram": supplement = RoadSupplement.TramTracks; return true;
                case "trolleybus": case "wires": supplement = RoadSupplement.TrolleybusWires; return true;
                case "noise-walls": case "noise-wall": case "walls": supplement = RoadSupplement.NoiseWalls; return true;
                default: supplement = default; return false;
            }
        }

        /// <summary>The supplements a cross-section has.</summary>
        public static List<RoadSupplement> Of(CrossSection section)
        {
            var list = new List<RoadSupplement>();
            foreach (RoadSupplement s in All)
            {
                if (Has(section, s))
                {
                    list.Add(s);
                }
            }

            return list;
        }
    }

    /// <summary>
    /// Kerbside parking choices for the HUD and console: bay layout, bays
    /// reserved for special uses, and the charger at charging bays. Each
    /// choice adds parking to a road that has none.
    /// </summary>
    public static class KerbParkingChoices
    {
        public static readonly ParkingLayout[] Layouts = { ParkingLayout.Parallel, ParkingLayout.Angled, ParkingLayout.Perpendicular };

        public static readonly BayUse[] Uses =
        {
            BayUse.Disabled, BayUse.EvCharging, BayUse.Loading, BayUse.Taxi, BayUse.Police, BayUse.Ambulance,
        };

        static CrossSection WithParking(CrossSection section) =>
            section.Has(LaneType.Parking) ? section : section.WithParking(RoadSide.Both, true);

        public static CrossSection SetLayout(CrossSection section, ParkingLayout layout) => WithParking(section).WithParkingLayout(layout);

        /// <summary>Reserves <paramref name="perHundred"/> bays per 100 m for a use; 0 takes them away (and keeps the parking).</summary>
        public static CrossSection SetReserved(CrossSection section, BayUse use, int perHundred) =>
            (perHundred > 0 ? WithParking(section) : section).WithReservedBays(use, perHundred);

        /// <summary>Turns a use on (one bay per 100 m, two for charging) or off.</summary>
        public static CrossSection ToggleReserved(CrossSection section, BayUse use) =>
            SetReserved(section, use, section.Kerb.PerHundred(use) > 0 && section.Has(LaneType.Parking) ? 0 : use == BayUse.EvCharging ? 2 : 1);

        /// <summary>Chooses the charger at charging bays, adding charging bays if there were none.</summary>
        public static CrossSection SetCharger(CrossSection section, ChargerKind charger)
        {
            CrossSection next = section.Kerb.EvCharging > 0 && section.Has(LaneType.Parking) ? section.Clone() : SetReserved(section, BayUse.EvCharging, 2);
            next.Kerb.Charger = charger;
            return next;
        }

        public static string LayoutName(ParkingLayout layout) => layout switch
        {
            ParkingLayout.Angled => Translations.Mark("Angled parking"),
            ParkingLayout.Perpendicular => Translations.Mark("Perpendicular parking"),
            _ => Translations.Mark("Parallel parking"),
        };

        public static string LayoutIcon(ParkingLayout layout) => layout switch
        {
            ParkingLayout.Angled => "slash",
            ParkingLayout.Perpendicular => "rectangle-vertical",
            _ => "rectangle-horizontal",
        };

        public static string UseName(BayUse use) => use switch
        {
            BayUse.Disabled => Translations.Mark("Bays for disabled drivers"),
            BayUse.EvCharging => Translations.Mark("Charging bays"),
            BayUse.Loading => Translations.Mark("Loading bays"),
            BayUse.Taxi => Translations.Mark("Taxi rank"),
            BayUse.Police => Translations.Mark("Police bays"),
            BayUse.Ambulance => Translations.Mark("Ambulance bays"),
            _ => Translations.Mark("Parking bays"),
        };

        public static string UseIcon(BayUse use) => use switch
        {
            BayUse.Disabled => "accessibility",
            BayUse.EvCharging => "battery-charging",
            BayUse.Loading => "truck",
            BayUse.Taxi => "car-taxi-front",
            BayUse.Police => "siren",
            BayUse.Ambulance => "ambulance",
            _ => "square-parking",
        };

        public static string ChargerName(ChargerKind charger) => charger switch
        {
            ChargerKind.AcFast => Translations.Mark("AC charger, 22 kW: a few hours"),
            ChargerKind.DcFast => Translations.Mark("DC charger, 50 kW: under an hour"),
            ChargerKind.DcHigh => Translations.Mark("DC charger, 150 kW: a short stop, needs medium voltage"),
            _ => Translations.Mark("AC charger, 7.4 kW: long stays"),
        };

        public static bool TryParseLayout(string text, out ParkingLayout layout)
        {
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "parallel": layout = ParkingLayout.Parallel; return true;
                case "angled": case "diagonal": layout = ParkingLayout.Angled; return true;
                case "perpendicular": case "bay": layout = ParkingLayout.Perpendicular; return true;
                default: layout = default; return false;
            }
        }

        public static bool TryParseUse(string text, out BayUse use)
        {
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "disabled": use = BayUse.Disabled; return true;
                case "ev": case "charging": use = BayUse.EvCharging; return true;
                case "loading": case "delivery": use = BayUse.Loading; return true;
                case "taxi": use = BayUse.Taxi; return true;
                case "police": use = BayUse.Police; return true;
                case "ambulance": use = BayUse.Ambulance; return true;
                default: use = default; return false;
            }
        }

        public static bool TryParseCharger(string text, out ChargerKind charger)
        {
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "ac": case "ac7": case "slow": charger = ChargerKind.AcSlow; return true;
                case "ac22": charger = ChargerKind.AcFast; return true;
                case "dc": case "dc50": charger = ChargerKind.DcFast; return true;
                case "dc150": case "hpc": charger = ChargerKind.DcHigh; return true;
                default: charger = default; return false;
            }
        }
    }
}
