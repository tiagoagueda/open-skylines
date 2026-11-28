using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>Which way a trade contract carries electricity or water.</summary>
    public enum TradeDirection : byte
    {
        /// <summary>The city buys from the neighbour.</summary>
        Import = 0,

        /// <summary>The city sells to the neighbour.</summary>
        Export = 1,
    }

    /// <summary>
    /// A contract with a neighbouring municipality (issue #245) for
    /// electricity or water through the interconnectors that reach it: up to
    /// <see cref="Capacity"/> either way, at a price fixed when it was signed,
    /// for a term of whole months.
    /// </summary>
    public sealed class TradeContract
    {
        public int Id;

        /// <summary>The neighbour's number on the territory layer (<see cref="TerritorySet"/>).</summary>
        public byte Neighbour;

        /// <summary><see cref="UtilityKind.Power"/> or <see cref="UtilityKind.Water"/>.</summary>
        public UtilityKind Kind;

        public TradeDirection Direction;

        /// <summary>Most it carries: watts of electricity or millilitres per second of water.</summary>
        public long Capacity;

        /// <summary>The price, thousandths of a cent a kWh (electricity) or a m³ (water).</summary>
        public long PriceMillicents;

        /// <summary>The calendar month it was signed in (<c>GameCalendar.MonthNumber</c>).</summary>
        public long StartMonth;

        /// <summary>Its term, whole months.</summary>
        public int Months;

        /// <summary>The first month it no longer runs.</summary>
        public long EndMonth => StartMonth + Months;

        public bool ActiveIn(long month) => month >= StartMonth && month < EndMonth;
    }

    /// <summary>What a neighbour would sign for now: its price and the most it would take or give.</summary>
    public struct TradeOffer
    {
        public byte Neighbour;
        public UtilityKind Kind;
        public TradeDirection Direction;

        /// <summary>Thousandths of a cent a kWh or a m³.</summary>
        public long PriceMillicents;

        /// <summary>The most it would contract for, on top of what it already has: watts or mL/s.</summary>
        public long MaxCapacity;
    }

    /// <summary>An outside connection of electricity or water, and the neighbour it reaches, at the last solve.</summary>
    public struct Interconnector
    {
        public byte Neighbour;
        public UtilityKind Kind;

        /// <summary>Most it carries: watts or mL/s.</summary>
        public long Capacity;

        /// <summary>What came in through it at the last solve: watts or mL/s.</summary>
        public long Output;
    }

    /// <summary>A month of trade with the neighbours at the rate of the last solve.</summary>
    public struct UtilityTradeMonth
    {
        /// <summary>Bought from neighbours under contract, and sold to them, euro cents.</summary>
        public long ImportCents, ExportCents;

        /// <summary>What the contracted imports would have cost as bulk supply: taken off the bulk bill, since they replace it.</summary>
        public long DisplacedPowerCents, DisplacedWaterCents;

        /// <summary>kWh of electricity and m³ of water bought and sold.</summary>
        public long PowerImportKwh, PowerExportKwh, WaterImportM3, WaterExportM3;

        public readonly long NetCents => ExportCents - ImportCents;
    }

    /// <summary>
    /// Trading electricity and water with the neighbouring municipalities
    /// (issue #245). Every power or water outside connection is an
    /// interconnector with the neighbour nearest it (<see cref="NeighbourAt"/>):
    /// the one whose land it stands on, else the closest. A contract with a
    /// neighbour runs through that neighbour's interconnectors, so a city with
    /// none towards it cannot sign.
    /// <list type="bullet">
    /// <item>Imports: what comes in through a neighbour's interconnectors at the
    /// last solve is bought under its import contracts first (in the order they
    /// were signed, each up to its capacity) at the contract price; the rest is
    /// bulk supply at the ruleset's price as before.</item>
    /// <item>Exports: the city sells what its own plants and works could still
    /// give (their spare: what they could give less what they gave), each
    /// export contract in turn up to its capacity, as far as the neighbour's
    /// interconnectors have room left by what came in through them.</item>
    /// </list>
    /// Prices follow the ruleset's bulk prices: a neighbour pays
    /// <see cref="ExportPricePermille"/> of them for what it buys and asks
    /// <see cref="ImportPricePermille"/> for what it sells, a little more or
    /// less by neighbour, and longer terms earn a better price
    /// (<see cref="TermPermillePerYear"/>). A neighbour contracts for at most a
    /// share of what its residents use (<see cref="PowerWattsPerResident"/>,
    /// <see cref="WaterMlpsPerResident"/>). Whole numbers only, so it is the
    /// same on every machine. Exports are worked out after the solve and do not
    /// load the lines between the plants and the interconnector.
    /// </summary>
    public static class UtilityTrade
    {
        /// <summary>Layout of <see cref="UtilityTradeBook.Write"/>.</summary>
        public const int SaveVersion = 1;

        /// <summary>What a neighbour pays for the city's electricity or water, thousandths of the bulk price.</summary>
        public const int ExportPricePermille = 850;

        /// <summary>What a neighbour asks for its own, thousandths of the bulk price.</summary>
        public const int ImportPricePermille = 950;

        /// <summary>How much each neighbour's prices differ from the others', either way, thousandths.</summary>
        public const int NeighbourSpreadPermille = 40;

        /// <summary>A better price for each year of term beyond the first, thousandths, up to <see cref="MaxTermPermille"/>.</summary>
        public const int TermPermillePerYear = 10;
        public const int MaxTermPermille = 40;

        /// <summary>Terms on offer, months.</summary>
        public const int MinMonths = 6, MaxMonths = 120;

        /// <summary>The most a neighbour contracts for, per resident: about half of what its people use on average.</summary>
        public const long PowerWattsPerResident = 300;
        public const long WaterMlpsPerResident = 1;

        /// <summary>Whether a utility can be traded: electricity and water.</summary>
        public static bool Tradable(UtilityKind kind) => kind == UtilityKind.Power || kind == UtilityKind.Water;

        /// <summary>
        /// The neighbour an interconnector at (<paramref name="x"/>, <paramref name="z"/>)
        /// reaches: the one whose land it stands on (an invented map's
        /// neighbours lie under the governed municipality, which is drawn over
        /// them), else the one whose boundary is closest (lowest number on a
        /// tie); 0 when the territory has no neighbours.
        /// </summary>
        public static byte NeighbourAt(TerritorySet territory, double x, double z)
        {
            if (territory == null) return 0;
            byte here = territory.ValueAt(x, z);
            if (TerritorySet.IsNeighbour(here)) return here;
            byte best = 0;
            double bestDistance = double.MaxValue;
            foreach (Municipality m in territory.All)
            {
                if (!TerritorySet.IsNeighbour(m.Number) || !m.HasShape) continue;
                if (m.Contains(x, z)) return m.Number;   // in number order, so the lowest
                double d = BoundaryDistance(m, x, z);
                if (d < bestDistance)
                {
                    best = m.Number;
                    bestDistance = d;
                }
            }

            return best;
        }

        /// <summary>The shortest distance from a point to a municipality's boundary, its edges and not only their ends.</summary>
        static double BoundaryDistance(Municipality m, double x, double z)
        {
            double best = double.MaxValue;
            foreach (BoundaryPoint[] ring in m.Rings)
            {
                for (int a = 0, b = ring.Length - 1; a < ring.Length; b = a++)
                {
                    double ex = ring[a].X - ring[b].X, ez = ring[a].Z - ring[b].Z;
                    double len = ex * ex + ez * ez;
                    double t = len > 0 ? Math.Max(0, Math.Min(1, ((x - ring[b].X) * ex + (z - ring[b].Z) * ez) / len)) : 0;
                    double dx = ring[b].X + t * ex - x, dz = ring[b].Z + t * ez - z;
                    best = Math.Min(best, dx * dx + dz * dz);
                }
            }

            return Math.Sqrt(best);
        }

        /// <summary>The bulk price the contract prices follow, thousandths of a cent a kWh or a m³.</summary>
        public static long BulkMillicents(UtilityKind kind, RoadCostRules prices) =>
            1000L * (kind == UtilityKind.Power ? prices.BulkElectricityCentsPerKwh : prices.BulkWaterCentsPerM3);

        /// <summary>A neighbour's own lean, -<see cref="NeighbourSpreadPermille"/> to +<see cref="NeighbourSpreadPermille"/>, from its number.</summary>
        static int Lean(byte neighbour, UtilityKind kind)
        {
            uint h = (uint)neighbour * 2654435761u ^ (uint)kind * 40503u;
            h ^= h >> 13;
            return (int)(h % (2 * NeighbourSpreadPermille + 1)) - NeighbourSpreadPermille;
        }

        /// <summary>
        /// What <paramref name="neighbour"/> offers now for a contract of
        /// <paramref name="months"/>: the price, and the most it takes on top
        /// of the contracts <paramref name="book"/> already has with it running
        /// in <paramref name="month"/>.
        /// </summary>
        public static TradeOffer Offer(NeighbourMunicipality neighbour, UtilityKind kind, TradeDirection direction, int months,
            RoadCostRules prices, UtilityTradeBook book, long month)
        {
            var offer = new TradeOffer { Neighbour = neighbour?.Number ?? 0, Kind = kind, Direction = direction };
            if (neighbour == null || !Tradable(kind)) return offer;

            int years = Math.Max(0, Math.Min(MaxMonths, months) / 12 - 1);
            int term = Math.Min(MaxTermPermille, years * TermPermillePerYear);
            int lean = Lean(neighbour.Number, kind);
            // A longer term is better for the city: the neighbour pays more for what it buys, asks less for what it sells.
            int permille = direction == TradeDirection.Export
                ? ExportPricePermille + lean + term
                : ImportPricePermille + lean - term;
            offer.PriceMillicents = BulkMillicents(kind, prices) * permille / 1000;

            long most = Math.Max(0, (long)neighbour.Population) * (kind == UtilityKind.Power ? PowerWattsPerResident : WaterMlpsPerResident);
            if (book != null)
            {
                foreach (TradeContract c in book.Contracts)
                {
                    if (c.Neighbour == neighbour.Number && c.Kind == kind && c.Direction == direction && c.ActiveIn(month)) most -= c.Capacity;
                }
            }

            offer.MaxCapacity = Math.Max(0, most);
            return offer;
        }

        /// <summary>
        /// How much each contract carried at the last solve (watts or mL/s), in
        /// the order of <paramref name="contracts"/> (those not running in
        /// <paramref name="month"/> carry nothing). <paramref name="links"/> are
        /// the interconnectors the city trades through; <paramref name="powerSpare"/>
        /// and <paramref name="waterSpare"/> what its own plants and works could
        /// still give.
        /// </summary>
        public static long[] Dispatch(IReadOnlyList<TradeContract> contracts, IEnumerable<Interconnector> links, long month,
            long powerSpare, long waterSpare)
        {
            var came = new Dictionary<(byte, UtilityKind), long>();
            var room = new Dictionary<(byte, UtilityKind), long>();
            foreach (Interconnector l in links)
            {
                if (l.Neighbour == 0 || !Tradable(l.Kind)) continue;
                var key = (l.Neighbour, l.Kind);
                came.TryGetValue(key, out long c);
                came[key] = c + Math.Max(0, l.Output);
                room.TryGetValue(key, out long r);
                room[key] = r + Math.Max(0, l.Capacity - Math.Max(0, l.Output));
            }

            var spare = new Dictionary<UtilityKind, long> { [UtilityKind.Power] = Math.Max(0, powerSpare), [UtilityKind.Water] = Math.Max(0, waterSpare) };
            var flows = new long[contracts.Count];
            for (int i = 0; i < contracts.Count; i++)
            {
                TradeContract c = contracts[i];
                if (!c.ActiveIn(month) || !Tradable(c.Kind)) continue;
                var key = (c.Neighbour, c.Kind);
                long flow;
                if (c.Direction == TradeDirection.Import)
                {
                    came.TryGetValue(key, out long left);
                    flow = Math.Min(c.Capacity, left);
                    came[key] = left - flow;
                }
                else
                {
                    room.TryGetValue(key, out long left);
                    flow = Math.Min(c.Capacity, Math.Min(left, spare[c.Kind]));
                    room[key] = left - flow;
                    spare[c.Kind] -= flow;
                }

                flows[i] = Math.Max(0, flow);
            }

            return flows;
        }

        /// <summary>A month of <paramref name="contracts"/> carrying <paramref name="flows"/> (from <see cref="Dispatch"/>), at their prices.</summary>
        public static UtilityTradeMonth Month(IReadOnlyList<TradeContract> contracts, long[] flows, RoadCostRules prices)
        {
            var m = new UtilityTradeMonth();
            for (int i = 0; i < contracts.Count; i++)
            {
                TradeContract c = contracts[i];
                long flow = flows[i];
                if (flow <= 0) continue;
                // kWh or m³ a month, as for bulk supply (UtilityCosts.BoughtMonth).
                double units = c.Kind == UtilityKind.Power
                    ? flow / 1000.0 * UtilityCosts.HoursPerMonth
                    : flow / 1_000_000.0 * 3600.0 * UtilityCosts.HoursPerMonth;
                long whole = (long)Math.Round(units);
                long cents = (long)Math.Round(units * c.PriceMillicents / 1000.0);
                long bulk = (long)Math.Round(units * BulkMillicents(c.Kind, prices) / 1000.0);
                if (c.Direction == TradeDirection.Import)
                {
                    m.ImportCents += cents;
                    if (c.Kind == UtilityKind.Power)
                    {
                        m.PowerImportKwh += whole;
                        m.DisplacedPowerCents += bulk;
                    }
                    else
                    {
                        m.WaterImportM3 += whole;
                        m.DisplacedWaterCents += bulk;
                    }
                }
                else
                {
                    m.ExportCents += cents;
                    if (c.Kind == UtilityKind.Power) m.PowerExportKwh += whole;
                    else m.WaterExportM3 += whole;
                }
            }

            return m;
        }

        /// <summary>
        /// What a facility could still give that the city may sell: power
        /// plants, and water works that give drinking water (not raw-water
        /// intakes, whose water goes through a treatment works, nor outside
        /// connections).
        /// </summary>
        public static bool Sells(FacilityType f) =>
            f != null && (f.Kind == UtilityKind.Power && f.Role == FacilityRole.Producer ||
                          f.Kind == UtilityKind.Water && (f.Role == FacilityRole.WaterTreatment || f.Role == FacilityRole.Producer && !f.RawWater));
    }

    /// <summary>The trade contracts of the game being played, signed and ended through the book; saved in <c>utilities.trade</c>.</summary>
    public sealed class UtilityTradeBook
    {
        readonly List<TradeContract> m_Contracts = new List<TradeContract>();

        /// <summary>Every contract still on the books, in the order signed.</summary>
        public IReadOnlyList<TradeContract> Contracts => m_Contracts;

        public int NextId { get; private set; } = 1;

        /// <summary>Changes with every contract signed, ended or run out, for those that recompute from the book.</summary>
        public int Revision { get; private set; }

        public TradeContract Find(int id) => m_Contracts.Find(c => c.Id == id);

        /// <summary>
        /// Signs a contract on <paramref name="offer"/> for <paramref name="capacity"/>
        /// and <paramref name="months"/>, from <paramref name="month"/>. Returns the
        /// contract, or null with <paramref name="reason"/> (an English message to translate).
        /// </summary>
        public TradeContract Sign(TradeOffer offer, long capacity, int months, long month, out string reason)
        {
            reason = null;
            if (offer.Neighbour == 0 || !UtilityTrade.Tradable(offer.Kind)) reason = Translations.Mark("There is no such neighbour to trade with.");
            else if (months < UtilityTrade.MinMonths || months > UtilityTrade.MaxMonths) reason = Translations.Mark("A contract runs for 6 to 120 months.");
            else if (capacity <= 0) reason = Translations.Mark("A contract needs a capacity above nothing.");
            else if (capacity > offer.MaxCapacity) reason = Translations.Mark("The neighbour will not contract for that much.");
            if (reason != null) return null;

            var c = new TradeContract
            {
                Id = NextId++, Neighbour = offer.Neighbour, Kind = offer.Kind, Direction = offer.Direction,
                Capacity = capacity, PriceMillicents = offer.PriceMillicents, StartMonth = month, Months = months,
            };
            m_Contracts.Add(c);
            Revision++;
            return c;
        }

        /// <summary>Ends a contract early; false when there is none with that id.</summary>
        public bool End(int id)
        {
            if (m_Contracts.RemoveAll(c => c.Id == id) == 0) return false;
            Revision++;
            return true;
        }

        /// <summary>Drops the contracts whose term is over by <paramref name="month"/>; returns them.</summary>
        public List<TradeContract> Expire(long month)
        {
            List<TradeContract> over = m_Contracts.FindAll(c => month >= c.EndMonth);
            if (over.Count > 0)
            {
                m_Contracts.RemoveAll(c => month >= c.EndMonth);
                Revision++;
            }

            return over;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(NextId);
            w.Write(m_Contracts.Count);
            foreach (TradeContract c in m_Contracts)
            {
                w.Write(c.Id);
                w.Write(c.Neighbour);
                w.Write((byte)c.Kind);
                w.Write((byte)c.Direction);
                w.Write(c.Capacity);
                w.Write(c.PriceMillicents);
                w.Write(c.StartMonth);
                w.Write(c.Months);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote (layout <paramref name="version"/>).</summary>
        public static UtilityTradeBook Read(BinaryReader r, int version = UtilityTrade.SaveVersion)
        {
            if (version > UtilityTrade.SaveVersion) throw new InvalidDataException("Trade contracts saved by a newer game (layout " + version + ").");
            var book = new UtilityTradeBook { NextId = r.ReadInt32() };
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                book.m_Contracts.Add(new TradeContract
                {
                    Id = r.ReadInt32(),
                    Neighbour = r.ReadByte(),
                    Kind = (UtilityKind)r.ReadByte(),
                    Direction = (TradeDirection)r.ReadByte(),
                    Capacity = r.ReadInt64(),
                    PriceMillicents = r.ReadInt64(),
                    StartMonth = r.ReadInt64(),
                    Months = r.ReadInt32(),
                });
            }

            return book;
        }
    }

    /// <summary>The trade contracts of the game being played (a new, empty book for each map).</summary>
    public static class UtilityTradeSession
    {
        static object s_Owner;
        static UtilityTradeBook s_Book;

        /// <summary>The book of <paramref name="owner"/> (the open map), a new one when the current belongs to another map.</summary>
        public static UtilityTradeBook For(object owner)
        {
            if (s_Book == null || !ReferenceEquals(s_Owner, owner)) Set(owner, new UtilityTradeBook());
            return s_Book;
        }

        /// <summary>The book if it belongs to <paramref name="owner"/>, else null.</summary>
        public static UtilityTradeBook Of(object owner) => s_Book != null && ReferenceEquals(s_Owner, owner) ? s_Book : null;

        public static void Set(object owner, UtilityTradeBook book)
        {
            s_Owner = owner;
            s_Book = book;
        }

        public static void Clear()
        {
            s_Owner = null;
            s_Book = null;
        }
    }
}
