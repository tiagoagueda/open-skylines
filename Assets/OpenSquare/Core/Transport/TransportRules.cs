using System;
using System.Collections.Generic;

namespace OpenSquare.Core.Transport
{
    /// <summary>Who owns public car parks or the buses. The player builds what the municipality owns.</summary>
    public enum TransportOwner : byte
    {
        Municipal,
        /// <summary>A metropolitan transport authority or an association of municipalities.</summary>
        Regional,
        State,
        /// <summary>Private operators: the municipality cannot build them.</summary>
        Private,
    }

    /// <summary>What one kind of facility costs to build and run, in euro cents.</summary>
    public sealed class TransportCost
    {
        /// <summary>Car parks: building cost of one bay on the first level.</summary>
        public long PerSpaceCents;

        /// <summary>Depots: building cost of one bus (or tram) bay.</summary>
        public long PerBayCents;

        /// <summary>Building cost of the facility itself, on top of the per-space or per-bay cost.</summary>
        public long FixedCents;

        /// <summary>Underground car parks: each level below the first costs this much more per bay, in basis points (1500 = 15 %): deeper excavation, more shoring, more pumping.</summary>
        public int DeeperLevelPremiumBp;

        /// <summary>Running cost a year: per bay (car parks), per bus bay (depots) and fixed.</summary>
        public long UpkeepPerSpaceCents;
        public long UpkeepPerBayCents;
        public long UpkeepFixedCents;
    }

    /// <summary>
    /// Ownership, costs and parking charges of car parks, bus depots and stops.
    /// Read from the ruleset's <c>networks</c> (owners of <c>parking</c> and
    /// <c>transit.bus</c>) and <c>transport_facilities</c> tables when a
    /// ruleset is activated (see docs/RULESETS.md); <see cref="Default"/>
    /// applies until then: the municipality owns everything, at typical
    /// Portuguese and European prices.
    /// </summary>
    public sealed class TransportRules
    {
        static TransportRules s_Current;

        /// <summary>The rules of the game in progress; <see cref="Default"/> until a ruleset sets them.</summary>
        public static TransportRules Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        /// <summary>
        /// God mode (the <c>GodModeGovernment</c> cheat): the player acts as the
        /// state too, so what the state owns (heavy and commuter rail's depots and
        /// stations) is theirs to build. Set with the game's rules.
        /// </summary>
        public static bool GodMode;

        /// <summary>Who owns public off-street car parks (network <c>parking</c>, part <c>off_street</c>).</summary>
        public TransportOwner ParkingOwner = TransportOwner.Municipal;

        /// <summary>Who runs the buses, their depots and stops, and builds coach terminals (network <c>transit</c>, part <c>bus</c>).</summary>
        public TransportOwner BusOwner = TransportOwner.Municipal;

        /// <summary>Who runs the trams and builds their depots (network <c>rail</c>, part <c>tram</c>).</summary>
        public TransportOwner TramOwner = TransportOwner.Municipal;

        /// <summary>Who builds rail stations and train depots (network <c>rail</c>, part <c>commuter</c>).</summary>
        public TransportOwner RailOwner = TransportOwner.Municipal;

        /// <summary>What a car pays an hour in a municipal car park, and at the kerb, in cents.</summary>
        public long ParkingFeePerHourCents = 100;
        public long StreetParkingFeePerHourCents;

        /// <summary>What a kWh costs at the municipality's kerb chargers, cents: AC (7.4 and 22 kW) and DC (50 and 150 kW).</summary>
        public long AcChargingFeePerKwhCents = 35;
        public long DcChargingFeePerKwhCents = 55;

        /// <summary>Share of private cars that are electric, percent (used by the stand-in car trips until households drive).</summary>
        public int EvSharePercent = 10;

        /// <summary>Share of electric cars with a wallbox at home / a charger at work, percent.</summary>
        public int HomeChargerPercent = 60;
        public int WorkChargerPercent = 25;

        readonly Dictionary<string, TransportCost> m_Costs = new Dictionary<string, TransportCost>(StringComparer.Ordinal);

        /// <summary>The cost of a type's <see cref="TransportFacilityType.CostKey"/>; free when the rules name none.</summary>
        public TransportCost Cost(string costKey) => costKey != null && m_Costs.TryGetValue(costKey, out TransportCost c) ? c : new TransportCost();

        public void SetCost(string costKey, TransportCost cost) => m_Costs[costKey] = cost ?? throw new ArgumentNullException(nameof(cost));

        public IEnumerable<string> CostKeys => m_Costs.Keys;

        public TransportOwner OwnerOf(TransportFacilityKind kind) => kind switch
        {
            TransportFacilityKind.BusDepot or TransportFacilityKind.BusStop or TransportFacilityKind.CoachTerminal => BusOwner,
            TransportFacilityKind.TramDepot => TramOwner,
            TransportFacilityKind.RailDepot or TransportFacilityKind.RailStation or TransportFacilityKind.FreightYard => RailOwner,
            _ => ParkingOwner,
        };

        /// <summary>
        /// Who builds a facility of this type: a depot with yards (issue #433)
        /// is its main system's (a metro depot the metro's owner, a train depot
        /// the main lines'), anything else its kind's (<see cref="OwnerOf(TransportFacilityKind)"/>).
        /// </summary>
        public TransportOwner OwnerOf(TransportFacilityType type) =>
            type != null && Transit.DepotYards.MainSystem(type) is Rail.RailKind system ? Rail.RailRules.Current.OwnerOf(system) : OwnerOf(type?.Kind ?? TransportFacilityKind.SurfaceParking);

        /// <summary>The ruleset's network and part for a kind, as in its <c>networks</c> table.</summary>
        public static (string network, string part) RulesetPart(TransportFacilityKind kind) => kind switch
        {
            TransportFacilityKind.BusDepot or TransportFacilityKind.BusStop or TransportFacilityKind.CoachTerminal => ("transit", "bus"),
            TransportFacilityKind.TramDepot => ("rail", "tram"),
            TransportFacilityKind.RailDepot or TransportFacilityKind.RailStation or TransportFacilityKind.FreightYard => ("rail", "commuter"),
            _ => ("parking", "off_street"),
        };

        /// <summary>
        /// Building cost of a facility, in cents. Underground car parks pay for
        /// every level, each deeper one dearer by the premium, and for the
        /// ground: <paramref name="groundFactorBp"/> (10 000 = ordinary soil)
        /// is where the geology's cost comes in once maps have subsurface
        /// layers (dewatering below the water table, rock).
        /// </summary>
        public long BuildCostCents(TransportFacilityType type, int levels, int groundFactorBp = 10_000)
        {
            TransportCost c = Cost(type.CostKey);
            long cents = c.FixedCents + c.PerBayCents * type.LineBays;
            if (type.IsParking)
            {
                int n = type.ClampLevels(levels);
                for (int level = 0; level < n; level++)
                {
                    long perSpace = type.IsUnderground ? c.PerSpaceCents * (10_000 + (long)c.DeeperLevelPremiumBp * level) / 10_000 : c.PerSpaceCents;
                    cents += perSpace * type.SpacesPerLevel;
                }
            }

            if (type.IsUnderground)
            {
                cents = cents * Math.Max(0, groundFactorBp) / 10_000;
            }

            return cents;
        }

        /// <summary>Running cost a month, in cents (a twelfth of the yearly upkeep, rounded down).</summary>
        public long MonthlyUpkeepCents(TransportFacilityType type, int levels)
        {
            TransportCost c = Cost(type.CostKey);
            long year = c.UpkeepFixedCents + c.UpkeepPerBayCents * type.LineBays + c.UpkeepPerSpaceCents * type.Spaces(levels);
            return year / 12;
        }

        /// <summary>
        /// The municipality owns everything. Prices are typical of Portugal
        /// and Western Europe in 2024: €2 500 a surface bay, €20 000 a
        /// multi-storey bay, €30 000 an underground bay on the first level and
        /// 15 % more for each level below, €200 000 a bus bay in a depot,
        /// €1.5 million a tram bay (track, wires, the traction substation and
        /// workshop share), €2 000 a stop pole and €12 000 a shelter (€45 000
        /// in a lay-by, the kerb built out round the bay), €600 000 a three-bay
        /// bus interchange, €450 000 a lay-by terminus with a 450 kW bus charger,
        /// a coach terminal €1.5 million and €50 000 for each
        /// coach it keeps; freight sidings €6.5 million, a goods shed €2.8 million; €1 an hour
        /// in a municipal car park.
        /// </summary>
        public static TransportRules Default()
        {
            var r = new TransportRules();
            r.SetCost("surface_parking", new TransportCost { PerSpaceCents = 250_000, UpkeepPerSpaceCents = 10_000 });
            r.SetCost("parking_garage", new TransportCost { PerSpaceCents = 2_000_000, UpkeepPerSpaceCents = 40_000 });
            r.SetCost("underground_parking", new TransportCost { PerSpaceCents = 3_000_000, DeeperLevelPremiumBp = 1_500, UpkeepPerSpaceCents = 60_000 });
            r.SetCost("bus_depot", new TransportCost { PerBayCents = 20_000_000, UpkeepPerBayCents = 600_000 });
            r.SetCost("tram_depot", new TransportCost { PerBayCents = 150_000_000, UpkeepPerBayCents = 2_500_000 });
            r.SetCost("rail_depot", new TransportCost { PerBayCents = 400_000_000, UpkeepPerBayCents = 6_000_000 });
            // Depots per system (#433): a metro's surface yard (sidings, sheds, wash, test track) €40 million and €3 million a train;
            // underground, the caverns' fit-out €150 million, and the box and shafts priced by the ground (UndergroundStations.BuildCostCents).
            r.SetCost("metro_depot", new TransportCost { FixedCents = 4_000_000_000, PerBayCents = 300_000_000, UpkeepFixedCents = 80_000_000, UpkeepPerBayCents = 5_000_000 });
            r.SetCost("metro_depot_underground", new TransportCost { FixedCents = 15_000_000_000, PerBayCents = 300_000_000, UpkeepFixedCents = 300_000_000, UpkeepPerBayCents = 8_000_000 });
            // Maglev and vacuum-tube depots (#420): guideway switches, levitation test track, vacuum airlocks.
            r.SetCost("maglev_depot", new TransportCost { FixedCents = 12_000_000_000, PerBayCents = 600_000_000, UpkeepFixedCents = 200_000_000, UpkeepPerBayCents = 10_000_000 });
            // A vacuum tube's station (#420): its four airlocks and the vacuum plant at the platform.
            r.SetCost("tube_station", new TransportCost { FixedCents = 6_000_000_000, UpkeepFixedCents = 120_000_000 });
            r.SetCost("vacuum_tube_depot", new TransportCost { FixedCents = 20_000_000_000, PerBayCents = 400_000_000, UpkeepFixedCents = 300_000_000, UpkeepPerBayCents = 8_000_000 });
            r.SetCost("rail_station", new TransportCost { FixedCents = 250_000_000, UpkeepFixedCents = 4_000_000 });
            r.SetCost("rail_station_main", new TransportCost { FixedCents = 420_000_000, UpkeepFixedCents = 6_500_000 });
            // A 400 m high-speed platform with its canopy, passing loops' points and the signalling for 300 km/h running (#209).
            r.SetCost("rail_station_highspeed", new TransportCost { FixedCents = 950_000_000, UpkeepFixedCents = 14_000_000 });
            // Underground: the fit-out (platforms, systems, signalling); the box and its stair heads come on top (UndergroundStations.BuildCostCents).
            r.SetCost("rail_station_underground", new TransportCost { FixedCents = 2_500_000_000, UpkeepFixedCents = 120_000_000 });
            r.SetCost("bus_stop", new TransportCost { FixedCents = 200_000, UpkeepFixedCents = 15_000 });
            r.SetCost("bus_shelter", new TransportCost { FixedCents = 1_200_000, UpkeepFixedCents = 60_000 });
            r.SetCost("bus_layby", new TransportCost { FixedCents = 4_500_000, UpkeepFixedCents = 90_000 });
            r.SetCost("bus_interchange", new TransportCost { FixedCents = 60_000_000, UpkeepFixedCents = 1_500_000 });
            // A lay-by shelter with a 450 kW pantograph mast and its grid connection (#189).
            r.SetCost("bus_charger", new TransportCost { FixedCents = 45_000_000, UpkeepFixedCents = 900_000 });
            // A bus rapid transit station (#421): an interchange's platform raised to the bus floor, enclosed, with ticket gates and machines.
            r.SetCost("brt_station", new TransportCost { FixedCents = 150_000_000, UpkeepFixedCents = 3_000_000 });
            // Freight yards (#208): four 120 m sidings with their points, the hardstanding along them and a floodlight mast; a goods shed with its siding.
            r.SetCost("freight_sidings", new TransportCost { FixedCents = 650_000_000, UpkeepFixedCents = 12_000_000 });
            r.SetCost("goods_shed", new TransportCost { FixedCents = 280_000_000, UpkeepFixedCents = 5_000_000 });
            r.SetCost("coach_terminal", new TransportCost { FixedCents = 150_000_000, PerBayCents = 5_000_000, UpkeepFixedCents = 4_000_000, UpkeepPerBayCents = 200_000 });
            return r;
        }
    }
}
