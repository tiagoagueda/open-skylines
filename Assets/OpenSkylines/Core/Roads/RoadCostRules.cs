using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.Roads
{
    /// <summary>What a road's price is made of, for the breakdown the road tool and the console show.</summary>
    public enum RoadCostItem : byte
    {
        /// <summary>Carriageway, pavements, shoulders, medians: the road's structure and its surface.</summary>
        Paving,
        /// <summary>Tree pits and verges.</summary>
        Trees,
        /// <summary>Pipes, cables and ducts under the road.</summary>
        Utilities,
        /// <summary>Tram track laid in the street.</summary>
        TramTrack,
        /// <summary>Tram contact wire and trolleybus wires, with their poles.</summary>
        Wires,
        /// <summary>Charge points at the kerb.</summary>
        Chargers,
        /// <summary>A railway: formation, ballast, sleepers, rails and its electrification, at the rail rules' price per track metre.</summary>
        Railway,
        /// <summary>Noise walls along the edges (issue #111): footings, posts and absorbent panels.</summary>
        NoiseWalls,
    }

    /// <summary>
    /// How much of everything a stretch of road holds: square metres of each
    /// kind of strip, metres of each pipe or cable, track and wire, charge
    /// points. Made from a cross-section and a length by <c>RoadCosts.Quantities</c>,
    /// priced by <see cref="RoadCostRules"/>. Plain data, so the prices can be
    /// tested without the game.
    /// </summary>
    public sealed class RoadCostQuantities
    {
        public RoadClass Class;

        /// <summary>Length of the road along its centre line, metres.</summary>
        public double Length;

        /// <summary>Square metres per (strip type, surface).</summary>
        public readonly Dictionary<(LaneType type, Surface surface), double> Area = new Dictionary<(LaneType, Surface), double>();

        /// <summary>Metres of each utility line; power split by voltage (rating 10 and up is medium voltage).</summary>
        public readonly Dictionary<(UtilityKind kind, bool medium), double> Lines = new Dictionary<(UtilityKind, bool), double>();

        /// <summary>Metres of tram track (one per tram lane).</summary>
        public double TramTrack;

        /// <summary>Metres of tram contact wire (one per tram track under wires).</summary>
        public double TramWire;

        /// <summary>Metres of trolleybus wire pairs (one pair per direction).</summary>
        public double TrolleybusWire;

        /// <summary>Square metres of noise wall (length along each walled edge times its height).</summary>
        public double NoiseWallArea;

        /// <summary>Charge points at the kerb, and their kind.</summary>
        public int ChargePoints;
        public ChargerKind Charger;

        public void AddArea(LaneType type, Surface surface, double squareMetres)
        {
            Area.TryGetValue((type, surface), out double a);
            Area[(type, surface)] = a + squareMetres;
        }

        public void AddLine(UtilityKind kind, bool medium, double metres)
        {
            Lines.TryGetValue((kind, medium), out double m);
            Lines[(kind, medium)] = m + metres;
        }
    }

    /// <summary>A price split into its items, in euro cents.</summary>
    public sealed class RoadCostEstimate
    {
        public static readonly RoadCostItem[] Items = (RoadCostItem[])Enum.GetValues(typeof(RoadCostItem));

        public readonly long[] Cents = new long[Items.Length];

        public long this[RoadCostItem item] => Cents[(int)item];

        public long Total
        {
            get
            {
                long t = 0;
                foreach (long c in Cents) t += c;
                return t;
            }
        }

        public void Add(RoadCostItem item, long cents) => Cents[(int)item] += cents;

        public static string Name(RoadCostItem item) => item switch
        {
            RoadCostItem.Trees => Translations.Mark("Street trees"),
            RoadCostItem.Utilities => Translations.Mark("Pipes and cables"),
            RoadCostItem.TramTrack => Translations.Mark("Tram track"),
            RoadCostItem.Wires => Translations.Mark("Overhead wires"),
            RoadCostItem.Chargers => Translations.Mark("Charge points"),
            RoadCostItem.Railway => Translations.Mark("Railway"),
            RoadCostItem.NoiseWalls => Translations.Mark("Noise walls"),
            _ => Translations.Mark("Paving"),
        };

        /// <summary>Lucide pictogram of an item.</summary>
        public static string Icon(RoadCostItem item) => item switch
        {
            RoadCostItem.Trees => "trees",
            RoadCostItem.Utilities => "pipette",
            RoadCostItem.TramTrack => "tram-front",
            RoadCostItem.Wires => "cable-car",
            RoadCostItem.Chargers => "battery-charging",
            RoadCostItem.Railway => "train-front",
            RoadCostItem.NoiseWalls => "brick-wall",
            _ => "construction",
        };
    }

    /// <summary>
    /// Who owns each kind of road and what roads cost to build, keep and
    /// remove. Read from the ruleset's <c>road_costs</c> table, owners from
    /// the <c>owner</c> of its <c>traffic.road_classes</c> (see
    /// docs/RULESETS.md); <see cref="Default"/> applies until a ruleset is
    /// active. Earthworks and viaducts are priced elsewhere (terraforming and
    /// <see cref="RoadEngineering"/>) and paid by the same owner.
    /// Money in euro cents, rates in basis points (10 000 = 100 %).
    /// </summary>
    public sealed class RoadCostRules
    {
        static RoadCostRules s_Current;

        /// <summary>The rules of the game in progress; <see cref="Default"/> until a ruleset sets them.</summary>
        public static RoadCostRules Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        public const int BasisPoints = 10_000;
        const long DayMs = 24L * 3600 * 1000;

        static readonly int ClassCount = Enum.GetValues(typeof(RoadClass)).Length;
        static readonly int SurfaceCount = Enum.GetValues(typeof(Surface)).Length;

        /// <summary>Who owns each road class.</summary>
        public readonly TransportOwner[] Owners = new TransportOwner[ClassCount];

        /// <summary>
        /// Road structure under a square metre of strip that carries vehicles
        /// (sub-base, base, kerbs, gullies), per road class; motorways and
        /// trunk roads are built for heavy lorries.
        /// </summary>
        public readonly long[] StructurePerSquareMetreCents = new long[ClassCount];

        /// <summary>Road structure under a square metre of pavement, verge or median.</summary>
        public long FootwayStructurePerSquareMetreCents = 2_500;

        /// <summary>The wearing surface itself, per square metre and per year, per <see cref="Surface"/>.</summary>
        public readonly long[] SurfacePerSquareMetreCents = new long[SurfaceCount];
        public readonly long[] SurfaceUpkeepPerSquareMetreCents = new long[SurfaceCount];

        /// <summary>Wear per class, basis points of the surface's upkeep (heavier traffic, more patching and resurfacing).</summary>
        public readonly int[] UpkeepFactorBp = new int[ClassCount];

        /// <summary>A planted strip: soil, kerbs, irrigation and a tree every 10 m, per square metre.</summary>
        public long PlantingPerSquareMetreCents = 15_000;

        /// <summary>Utility lines laid with the road (trench, bedding, pipe or cable, reinstatement), per metre; power split by voltage.</summary>
        public readonly Dictionary<(UtilityKind kind, bool medium), long> LinePerMetreCents = new Dictionary<(UtilityKind, bool), long>();

        /// <summary>Tram track embedded in the street per metre of track, and contact wire with its poles per metre of track.</summary>
        public long TramTrackPerMetreCents = 150_000;
        public long TramWirePerMetreCents = 60_000;

        /// <summary>A pair of trolleybus wires with poles and feeders, per metre and direction.</summary>
        public long TrolleybusWirePerMetreCents = 40_000;

        /// <summary>
        /// A noise wall per square metre of its face: piled footings, steel
        /// posts and absorbent aluminium or timber panels (about €300 to €500
        /// a square metre in Western Europe in the 2020s).
        /// </summary>
        public long NoiseWallPerSquareMetreCents = 35_000;

        /// <summary>One charge point, installed and connected, per kind.</summary>
        public readonly long[] ChargerCents = new long[4];

        /// <summary>Upkeep a year, basis points of the build price: trees, utilities, track and wires, chargers (paving uses the surface upkeep).</summary>
        public int TreesUpkeepBp = 400;
        public int UtilitiesUpkeepBp = 100;
        public int TrackUpkeepBp = 300;
        public int WiresUpkeepBp = 300;
        public int ChargersUpkeepBp = 800;
        public int NoiseWallsUpkeepBp = 100;

        /// <summary>
        /// What the municipality pays for bulk supply bought through outside
        /// connections into the utility networks it runs: electricity a kWh
        /// (wholesale with the grid charges at the connection), water a m³
        /// (the bulk tariff), natural gas a kWh at the city gate.
        /// </summary>
        public long BulkElectricityCentsPerKwh = 10;
        public long BulkWaterCentsPerM3 = 60;
        public long BulkGasCentsPerKwh = 4;

        /// <summary>
        /// What customers pay for the utilities (<see cref="Utilities.UtilityTariffs"/>):
        /// electricity a kWh and a standing charge a month for each
        /// connection, water a m³, sewage a m³ of the water let into a sewer,
        /// gas and district heat a kWh. The ruleset's <c>road_costs.tariffs</c>.
        /// </summary>
        public long TariffElectricityCentsPerKwh = 20;
        public long TariffElectricityStandingCents = 600;
        public long TariffWaterCentsPerM3 = 150;
        public long TariffSewageCentsPerM3 = 120;
        public long TariffGasCentsPerKwh = 8;
        public long TariffHeatingCentsPerKwh = 10;

        /// <summary>
        /// Demolition: within <see cref="RefundDays"/> of being built a road
        /// gives back <see cref="RecentRefundBp"/> of its price (a mistake undone);
        /// later it gives back <see cref="LaterRefundBp"/> and removing it costs
        /// <see cref="DemolitionBp"/> of its price.
        /// </summary>
        public int RefundDays = 1;
        public int RecentRefundBp = BasisPoints;
        public int LaterRefundBp;
        public int DemolitionBp = 500;

        /// <summary>
        /// Rebuilding a road with a new layout re-lays this share of the new
        /// paving on top of any extra area (markings, kerbs moved, resurfacing).
        /// </summary>
        public int ReworkBp = 1_500;

        /// <summary>Who owns roads of the class: the ruleset's owner, unless god mode bought or sold the class (<see cref="Politics.NationalAssets"/>, issue #330).</summary>
        public TransportOwner OwnerOf(RoadClass roadClass) =>
            Politics.NationalAssets.TryRoad(roadClass, out TransportOwner traded) ? traded
            : (int)roadClass < Owners.Length ? Owners[(int)roadClass] : TransportOwner.Municipal;

        /// <summary>True when the state, not the municipality, builds and keeps roads of this class.</summary>
        public bool IsState(RoadClass roadClass) => OwnerOf(roadClass) == TransportOwner.State;

        /// <summary>The price of building the quantities, by item.</summary>
        public RoadCostEstimate Build(RoadCostQuantities q)
        {
            var e = new RoadCostEstimate();
            if (q == null)
            {
                return e;
            }

            long structure = StructurePerSquareMetreCents[(int)q.Class];
            foreach (KeyValuePair<(LaneType type, Surface surface), double> a in q.Area)
            {
                if (a.Key.type == LaneType.Planting)
                {
                    e.Add(RoadCostItem.Trees, Cents(a.Value * PlantingPerSquareMetreCents));
                    continue;
                }

                long perSquareMetre = (CarriesVehicles(a.Key.type) ? structure : FootwayStructurePerSquareMetreCents) +
                    SurfacePerSquareMetreCents[(int)a.Key.surface];
                e.Add(RoadCostItem.Paving, Cents(a.Value * perSquareMetre));
            }

            foreach (KeyValuePair<(UtilityKind kind, bool medium), double> l in q.Lines)
            {
                if (LinePerMetreCents.TryGetValue(l.Key, out long perMetre))
                {
                    e.Add(RoadCostItem.Utilities, Cents(l.Value * perMetre));
                }
            }

            e.Add(RoadCostItem.TramTrack, Cents(q.TramTrack * TramTrackPerMetreCents));
            e.Add(RoadCostItem.Wires, Cents(q.TramWire * TramWirePerMetreCents + q.TrolleybusWire * TrolleybusWirePerMetreCents));
            e.Add(RoadCostItem.Chargers, q.ChargePoints * ChargerCents[(int)q.Charger % ChargerCents.Length]);
            e.Add(RoadCostItem.NoiseWalls, Cents(q.NoiseWallArea * NoiseWallPerSquareMetreCents));
            return e;
        }

        /// <summary>The price of keeping the quantities for a year, by item.</summary>
        public RoadCostEstimate UpkeepPerYear(RoadCostQuantities q)
        {
            var e = new RoadCostEstimate();
            if (q == null)
            {
                return e;
            }

            int factor = UpkeepFactorBp[(int)q.Class];
            foreach (KeyValuePair<(LaneType type, Surface surface), double> a in q.Area)
            {
                if (a.Key.type != LaneType.Planting)
                {
                    e.Add(RoadCostItem.Paving, Cents(a.Value * SurfaceUpkeepPerSquareMetreCents[(int)a.Key.surface] * factor / BasisPoints));
                }
            }

            RoadCostEstimate build = Build(q);
            e.Add(RoadCostItem.Trees, build[RoadCostItem.Trees] * TreesUpkeepBp / BasisPoints);
            e.Add(RoadCostItem.Utilities, build[RoadCostItem.Utilities] * UtilitiesUpkeepBp / BasisPoints);
            e.Add(RoadCostItem.TramTrack, build[RoadCostItem.TramTrack] * TrackUpkeepBp / BasisPoints);
            e.Add(RoadCostItem.Wires, build[RoadCostItem.Wires] * WiresUpkeepBp / BasisPoints);
            e.Add(RoadCostItem.Chargers, build[RoadCostItem.Chargers] * ChargersUpkeepBp / BasisPoints);
            e.Add(RoadCostItem.NoiseWalls, build[RoadCostItem.NoiseWalls] * NoiseWallsUpkeepBp / BasisPoints);
            return e;
        }

        /// <summary>
        /// The price of rebuilding a road from one layout to another: each item
        /// that grows costs its difference (nothing is paid back for what goes),
        /// and a changed layout re-lays <see cref="ReworkBp"/> of the new paving.
        /// </summary>
        public RoadCostEstimate Upgrade(RoadCostQuantities from, RoadCostQuantities to, bool layoutChanged)
        {
            RoadCostEstimate a = Build(from), b = Build(to);
            var e = new RoadCostEstimate();
            foreach (RoadCostItem item in RoadCostEstimate.Items)
            {
                e.Add(item, Math.Max(0, b[item] - a[item]));
            }

            if (layoutChanged)
            {
                e.Add(RoadCostItem.Paving, b[RoadCostItem.Paving] * ReworkBp / BasisPoints);
            }

            return e;
        }

        /// <summary>
        /// What removing a road built for <paramref name="builtPrice"/> does to
        /// the owner's money: positive is a refund, negative a cost.
        /// <paramref name="ageMs"/> is how long ago it was built; negative when unknown (old roads).
        /// </summary>
        public long DemolitionCents(long builtPrice, long ageMs) => DemolitionCents(builtPrice, ageMs, -1);

        /// <summary>
        /// As <see cref="DemolitionCents(long, long)"/>, but what comes back is a
        /// share of <paramref name="paidCents"/>, what the owner actually paid
        /// for the road (issue #543): a road built free (the scenario editor, a
        /// console demo) gives nothing back, a road paid with a trench or on
        /// rock gives back what it cost. The demolition itself is priced from
        /// <paramref name="builtPrice"/>. Negative <paramref name="paidCents"/>:
        /// not known (roads saved before it was kept), refunded from the price.
        /// </summary>
        public long DemolitionCents(long builtPrice, long ageMs, long paidCents)
        {
            long basis = paidCents < 0 ? builtPrice : paidCents;
            if (ageMs >= 0 && ageMs < RefundDays * DayMs)
            {
                return basis * RecentRefundBp / BasisPoints;
            }

            return basis * LaterRefundBp / BasisPoints - builtPrice * DemolitionBp / BasisPoints;
        }

        static bool CarriesVehicles(LaneType type) =>
            type == LaneType.Driving || type == LaneType.Bus || type == LaneType.Parking || type == LaneType.SharedLeftTurn ||
            type == LaneType.Shoulder || type == LaneType.LightRail || type == LaneType.Construction || type == LaneType.Biking;

        static long Cents(double value) => (long)Math.Round(value);

        /// <summary>A deep copy, for rulesets to change.</summary>
        public RoadCostRules Clone() => CopyOf(this);

        static RoadCostRules CopyOf(RoadCostRules from)
        {
            var c = new RoadCostRules();
            foreach (System.Reflection.FieldInfo f in typeof(RoadCostRules).GetFields())
            {
                if (f.IsStatic || f.IsLiteral)
                {
                    continue;
                }

                object v = f.GetValue(from);
                if (v is Array array)
                {
                    Array.Copy(array, (Array)f.GetValue(c), array.Length);
                }
                else if (v is Dictionary<(UtilityKind, bool), long> lines)
                {
                    foreach (KeyValuePair<(UtilityKind, bool), long> p in lines) c.LinePerMetreCents[p.Key] = p.Value;
                }
                else if (!f.IsInitOnly)
                {
                    f.SetValue(c, v);
                }
            }

            return c;
        }

        /// <summary>
        /// Western European prices of the 2020s. A new 12 m local street costs
        /// about €1 100 a metre before services; with water, sewer, storm drain,
        /// low voltage and fibre under it about €3 400 a metre. A motorway
        /// (2 x 2 lanes) about €4 000 a metre on flat ground, before earthworks
        /// and structures. Trunk roads and motorways are the state's.
        /// </summary>
        public static RoadCostRules Default()
        {
            var r = new RoadCostRules();
            for (int i = 0; i < ClassCount; i++)
            {
                r.Owners[i] = TransportOwner.Municipal;
                r.UpkeepFactorBp[i] = BasisPoints;
            }

            r.Owners[(int)RoadClass.Trunk] = TransportOwner.State;
            r.Owners[(int)RoadClass.Motorway] = TransportOwner.State;

            void Class(RoadClass c, long structure, int wearBp)
            {
                r.StructurePerSquareMetreCents[(int)c] = structure;
                r.UpkeepFactorBp[(int)c] = wearBp;
            }

            Class(RoadClass.Local, 6_000, 10_000);
            Class(RoadClass.Collector, 7_000, 12_000);
            Class(RoadClass.Arterial, 8_000, 14_000);
            Class(RoadClass.Rural, 5_000, 10_000);
            Class(RoadClass.Footway, 2_500, 5_000);
            Class(RoadClass.Trunk, 8_500, 16_000);
            Class(RoadClass.Motorway, 11_000, 20_000);

            foreach (Surface s in (Surface[])Enum.GetValues(typeof(Surface)))
            {
                SurfaceInfo info = SurfaceInfo.Of(s);
                r.SurfacePerSquareMetreCents[(int)s] = (long)Math.Round(info.BuildCostPerM2 * 100.0);
                r.SurfaceUpkeepPerSquareMetreCents[(int)s] = (long)Math.Round(info.UpkeepPerM2 * 100.0);
            }

            r.LinePerMetreCents[(UtilityKind.Water, false)] = 45_000;
            r.LinePerMetreCents[(UtilityKind.Gas, false)] = 25_000;
            r.LinePerMetreCents[(UtilityKind.Fibre, false)] = 8_000;
            r.LinePerMetreCents[(UtilityKind.Copper, false)] = 6_000;
            r.LinePerMetreCents[(UtilityKind.Coax, false)] = 6_000;
            r.LinePerMetreCents[(UtilityKind.Power, false)] = 15_000;
            r.LinePerMetreCents[(UtilityKind.Power, true)] = 30_000;
            r.LinePerMetreCents[(UtilityKind.Sewage, false)] = 90_000;
            r.LinePerMetreCents[(UtilityKind.Storm, false)] = 80_000;
            r.LinePerMetreCents[(UtilityKind.Heating, false)] = 180_000;

            r.ChargerCents[(int)ChargerKind.AcSlow] = 300_000;
            r.ChargerCents[(int)ChargerKind.AcFast] = 600_000;
            r.ChargerCents[(int)ChargerKind.DcFast] = 3_500_000;
            r.ChargerCents[(int)ChargerKind.DcHigh] = 9_000_000;
            return r;
        }

        /// <summary>Ruleset keys of the road classes in <see cref="Owners"/> and the class tables.</summary>
        public static string Key(RoadClass c) => c.ToString().ToLowerInvariant();

        /// <summary>Ruleset keys of utility lines: water, gas, fibre, telephone, cable_tv, low_voltage, medium_voltage, sewer, storm, heating.</summary>
        public static readonly (string key, UtilityKind kind, bool medium)[] LineKeys =
        {
            ("water", UtilityKind.Water, false), ("gas", UtilityKind.Gas, false), ("fibre", UtilityKind.Fibre, false),
            ("telephone", UtilityKind.Copper, false), ("cable_tv", UtilityKind.Coax, false),
            ("low_voltage", UtilityKind.Power, false), ("medium_voltage", UtilityKind.Power, true), ("sewer", UtilityKind.Sewage, false),
            ("storm", UtilityKind.Storm, false), ("heating", UtilityKind.Heating, false),
        };

        /// <summary>Ruleset keys of charger kinds: ac7, ac22, dc50, dc150.</summary>
        public static readonly (string key, ChargerKind kind)[] ChargerKeys =
        {
            ("ac7", ChargerKind.AcSlow), ("ac22", ChargerKind.AcFast), ("dc50", ChargerKind.DcFast), ("dc150", ChargerKind.DcHigh),
        };

        /// <summary>Ruleset keys of surfaces.</summary>
        public static string Key(Surface s) => s.ToString().ToLowerInvariant();
    }
}
