using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Services
{
    /// <summary>What a waste facility does with the waste it takes (issue #284).</summary>
    public enum WasteFacilityKind : byte
    {
        /// <summary>Buries anything, filling up over the years (capacity: tonnes in all).</summary>
        Landfill,

        /// <summary>Sorts the recyclable stream and sells what it recovers (capacity: tonnes a day).</summary>
        Recycling,

        /// <summary>Composts the organic stream (capacity: tonnes a day).</summary>
        Composting,

        /// <summary>Burns anything (capacity: tonnes a day). The utilities' waste-to-energy plant is one, making power.</summary>
        Incinerator,

        /// <summary>Takes refuse trucks' loads close by and sends them on in bulk (capacity: tonnes a day).</summary>
        Transfer,
    }

    /// <summary>The streams mixed waste is split into (<see cref="WasteFacilityRules.Split"/>).</summary>
    public enum WasteStream : byte
    {
        /// <summary>Paper, card, glass, metal and packaging.</summary>
        Recyclable,

        /// <summary>Food and garden waste.</summary>
        Organic,

        /// <summary>What is left, and the rejects of sorting and composting.</summary>
        Residual,
    }

    /// <summary>
    /// A service type's waste facility (its <c>waste</c> table, issue #284):
    /// what it does and what it costs or earns a tonne.
    /// </summary>
    public sealed class WasteFacilitySpec
    {
        public WasteFacilityKind Kind;

        /// <summary>Share of the stream it takes that it recovers, per cent (recycling, composting); the rest is rejects, which go on as residual waste.</summary>
        public int RecoveryPercent = 100;

        /// <summary>Paid a tonne taken, cents (landfill and incineration tax), booked on <c>disposal:&lt;kind&gt;</c>.</summary>
        public long FeeCentsPerTonne;

        /// <summary>Earned a tonne recovered, cents (sold materials, compost), booked as income on <c>sales:&lt;kind&gt;</c>.</summary>
        public long PriceCentsPerTonne;

        /// <summary>Within this of it homes suffer its smell and noise, metres; 0 for none.</summary>
        public int NuisanceMetres;

        /// <summary>Null when it is sound, else why not.</summary>
        public string Check(string typeId)
        {
            if (RecoveryPercent < 0 || RecoveryPercent > 100) return $"service '{typeId}': waste recovery must be 0 to 100 per cent";
            if (FeeCentsPerTonne < 0 || PriceCentsPerTonne < 0) return $"service '{typeId}': waste fee and price must not be negative";
            if (NuisanceMetres < 0 || NuisanceMetres > 5000) return $"service '{typeId}': waste nuisance must be 0 to 5000 m";
            return null;
        }

        /// <summary>The kind's content name (landfill, recycling, composting, incinerator, transfer).</summary>
        public static string Name(WasteFacilityKind kind) => kind switch
        {
            WasteFacilityKind.Landfill => "landfill",
            WasteFacilityKind.Recycling => "recycling",
            WasteFacilityKind.Composting => "composting",
            WasteFacilityKind.Incinerator => "incinerator",
            _ => "transfer",
        };

        public static bool TryParse(string text, out WasteFacilityKind kind)
        {
            foreach (WasteFacilityKind k in new[] { WasteFacilityKind.Landfill, WasteFacilityKind.Recycling, WasteFacilityKind.Composting, WasteFacilityKind.Incinerator, WasteFacilityKind.Transfer })
            {
                if (Name(k) == text)
                {
                    kind = k;
                    return true;
                }
            }

            kind = WasteFacilityKind.Landfill;
            return false;
        }
    }

    /// <summary>The numbers of where waste goes (issue #284, docs/design/SERVICES.md "Waste facilities"). Constants for now.</summary>
    public static class WasteFacilityRules
    {
        /// <summary>Share of collected mixed waste that is recyclable (paper, glass, metal, packaging), per cent.</summary>
        public const int RecyclablePercent = 40;

        /// <summary>Share that is organic (food and garden), per cent. The rest is residual.</summary>
        public const int OrganicPercent = 35;

        /// <summary>A refuse truck's haul, cents a tonne-kilometre (a 9 t truck with its crew, about € 5 a km).</summary>
        public const long TruckCentsPerTonneKm = 60;

        /// <summary>A bulk trailer's haul from a transfer station, cents a tonne-kilometre (25 t, about € 2 a km).</summary>
        public const long BulkCentsPerTonneKm = 8;

        /// <summary>Tipping, compacting and loading at a transfer station, cents a tonne.</summary>
        public const long TransferCentsPerTonne = 600;

        /// <summary>Roads are this much longer than the straight line, per cent.</summary>
        public const int RoadPercent = 130;

        /// <summary>The region's facilities are this far off, km: the haul part of the export rate, which a transfer station makes a bulk haul.</summary>
        public const int ExportHaulKm = 40;

        /// <summary>The utilities' waste-to-energy plant (<c>power.waste_to_energy</c>, 10 MW) burns this much a day, tonnes.</summary>
        public const int WasteToEnergyTonnesPerDay = 300;

        /// <summary>Its waste tax, cents a tonne (booked on <c>disposal:incinerator</c>).</summary>
        public const long WasteToEnergyFeeCentsPerTonne = 1_000;

        /// <summary>The utility facility type that is an incinerator.</summary>
        public const string WasteToEnergyType = "power.waste_to_energy";

        /// <summary>Quality of life points lost right at a smelly facility (fading to none at its nuisance distance).</summary>
        public const int QualityLoss = 15;

        /// <summary>Share of a plot's value lost right at it, thousandths.</summary>
        public const int LandValueLossPermille = 250;

        /// <summary>Budget line of the trucks' and trailers' haul to the facilities.</summary>
        public const string HaulLine = "disposal:haul";

        /// <summary>Splits mixed waste into its streams (recyclable, organic, residual), grams; the residual takes the rounding.</summary>
        public static (long recyclable, long organic, long residual) Split(long grams)
        {
            grams = Math.Max(0, grams);
            long r = grams * RecyclablePercent / 100;
            long o = grams * OrganicPercent / 100;
            return (r, o, grams - r - o);
        }

        /// <summary>Cents to haul <paramref name="grams"/> <paramref name="metres"/> (straight line) at a rate a tonne-km.</summary>
        public static long Haul(long grams, double metres, long centsPerTonneKm)
        {
            if (grams <= 0 || metres <= 0) return 0;
            long road = (long)Math.Round(metres * RoadPercent / 100.0, MidpointRounding.AwayFromZero);
            return (grams * centsPerTonneKm * road + 500_000_000L) / 1_000_000_000L;
        }

        /// <summary>Cents a tonne rate for some grams, rounded.</summary>
        public static long PerTonne(long grams, long centsPerTonne) => grams <= 0 ? 0 : (grams * centsPerTonne + 500_000) / 1_000_000;

        /// <summary>Quality of life points lost to a facility nuisance of 0 to 100.</summary>
        public static int QualityPenalty(int nuisance) => Math.Max(0, Math.Min(100, nuisance)) * QualityLoss / 100;

        /// <summary>A plot's value under a facility nuisance of 0 to 100, thousandths.</summary>
        public static int LandValuePermille(int nuisance) => 1000 - Math.Max(0, Math.Min(100, nuisance)) * LandValueLossPermille / 100;
    }

    /// <summary>One waste facility as the sink sees it (rebuilt from the buildings; not saved).</summary>
    public struct WasteFacilitySite
    {
        /// <summary>The service building's id; for a utility waste-to-energy plant, <see cref="WasteFacilities.UtilityKey"/> of its persistent id (negative).</summary>
        public long Key;
        public WasteFacilityKind Kind;
        public float X;
        public float Z;

        /// <summary>Open and staffed: it takes waste.</summary>
        public bool Working;

        /// <summary>Landfill: tonnes it holds in all. Others: grams a day it takes (at its staffing).</summary>
        public long CapacityGrams;

        public int RecoveryPercent;
        public long FeeCentsPerTonne;
        public long PriceCentsPerTonne;
        public int NuisanceMetres;

        /// <summary>A site for a service building of a type with a <c>waste</c> table, or false.</summary>
        public static bool From(ServicePoint p, ServiceType t, out WasteFacilitySite site)
        {
            site = default;
            if (t?.Waste == null) return false;
            WasteFacilitySpec w = t.Waste;
            long capacity = (long)Math.Max(0, t.Capacity) * 1_000_000L;
            if (w.Kind != WasteFacilityKind.Landfill) capacity = capacity * Math.Max(0, Math.Min(10_000, p.StaffingBp)) / 10_000;
            site = new WasteFacilitySite
            {
                Key = p.Id,
                Kind = w.Kind,
                X = p.X,
                Z = p.Z,
                Working = p.Open && p.StaffingBp > 0,
                CapacityGrams = capacity,
                RecoveryPercent = w.RecoveryPercent,
                FeeCentsPerTonne = w.FeeCentsPerTonne,
                PriceCentsPerTonne = w.PriceCentsPerTonne,
                NuisanceMetres = w.NuisanceMetres,
            };
            return true;
        }

        /// <summary>A utility waste-to-energy plant (it runs whatever the services budget).</summary>
        public static WasteFacilitySite WasteToEnergy(ulong persistentId, float x, float z) => new WasteFacilitySite
        {
            Key = WasteFacilities.UtilityKey(persistentId),
            Kind = WasteFacilityKind.Incinerator,
            X = x,
            Z = z,
            Working = true,
            CapacityGrams = WasteFacilityRules.WasteToEnergyTonnesPerDay * 1_000_000L,
            RecoveryPercent = 100,
            FeeCentsPerTonne = WasteFacilityRules.WasteToEnergyFeeCentsPerTonne,
        };
    }

    /// <summary>What the waste facilities have done since the game started (saved). Grams and cents.</summary>
    public sealed class WasteFacilityStats
    {
        public long Recycled;
        public long Composted;
        public long Incinerated;
        public long Landfilled;

        /// <summary>Sorting and composting rejects sent on as residual waste.</summary>
        public long Rejects;

        /// <summary>Through a transfer station (to a facility or out of the map).</summary>
        public long Transferred;

        /// <summary>Out of the map through a transfer station.</summary>
        public long ExportedInBulk;

        public long CostCents;
        public long RevenueCents;
    }

    /// <summary>
    /// The city's waste facilities as one waste sink (issue #284; docs/design/SERVICES.md
    /// "Waste facilities"): each truckload brought back to a depot is split into
    /// streams (<see cref="WasteFacilityRules.Split"/>); recyclables go to
    /// recycling, organics to composting (each up to its tonnes a day, the
    /// rejects on as residual), and the residual, with whatever found no room,
    /// to incinerators (the utilities' waste-to-energy plants among them) and
    /// then landfills, which fill up for good. Every part goes to the facility
    /// cheapest to haul to (ties by key), straight from the depot or through
    /// a transfer station when that is cheaper (trucks unload close by, a
    /// trailer hauls on); what nothing takes goes out of the map through a
    /// transfer station when that is cheaper than the trucks taking it, else
    /// back to the ledger (<see cref="ExportWasteSink"/>). Haul, fees and
    /// sales are booked through <see cref="Pay"/> and <see cref="Receive"/>.
    /// Pure and deterministic; the landfills' fill and the day's intakes are
    /// saved (<see cref="Write"/>); the sites are not (<see cref="SetSites"/>).
    /// </summary>
    public sealed class WasteFacilities : IWasteSink
    {
        readonly SortedDictionary<long, WasteFacilitySite> m_Sites = new SortedDictionary<long, WasteFacilitySite>();
        readonly SortedDictionary<long, long> m_Filled = new SortedDictionary<long, long>();
        readonly SortedDictionary<long, long> m_Today = new SortedDictionary<long, long>();
        readonly SortedDictionary<long, long> m_Yesterday = new SortedDictionary<long, long>();

        /// <summary>Books a cost (line, cents); null: free.</summary>
        public Action<string, long> Pay;

        /// <summary>Books an income (line, cents); null: none.</summary>
        public Action<string, long> Receive;

        /// <summary>Called before each load is taken, to bring the sites up to date; may be null.</summary>
        public Action BeforeAccept;

        /// <summary>The rate of the trucks taking waste out of the map, cents a tonne (the ledger's <see cref="ExportWasteSink.CentsPerTonne"/>).</summary>
        public long ExportCentsPerTonne = 14_000;

        public WasteFacilityStats Stats { get; private set; } = new WasteFacilityStats();

        /// <summary>The sites, by key.</summary>
        public IEnumerable<WasteFacilitySite> Sites => m_Sites.Values;

        /// <summary>A negative key for a utility plant's persistent id, apart from service building ids.</summary>
        public static long UtilityKey(ulong persistentId) => -1L - (long)(persistentId & 0x3FFF_FFFF_FFFF_FFFFUL);

        /// <summary>The facilities now, replacing the last ones (their fill and intakes are kept).</summary>
        public void SetSites(IEnumerable<WasteFacilitySite> sites)
        {
            m_Sites.Clear();
            if (sites == null) return;
            foreach (WasteFacilitySite s in sites) m_Sites[s.Key] = s;
        }

        public bool TryGetSite(long key, out WasteFacilitySite site) => m_Sites.TryGetValue(key, out site);

        /// <summary>Grams a landfill holds.</summary>
        public long Filled(long key) => m_Filled.TryGetValue(key, out long g) ? g : 0;

        /// <summary>Grams a facility took today (a transfer station: passed through).</summary>
        public long Today(long key) => m_Today.TryGetValue(key, out long g) ? g : 0;

        /// <summary>Grams it took yesterday.</summary>
        public long Yesterday(long key) => m_Yesterday.TryGetValue(key, out long g) ? g : 0;

        /// <summary>Room left now, grams: a landfill's until full, the others' today.</summary>
        public long Room(long key)
        {
            if (!m_Sites.TryGetValue(key, out WasteFacilitySite s) || !s.Working) return 0;
            long used = s.Kind == WasteFacilityKind.Landfill ? Filled(key) : Today(key);
            return Math.Max(0, s.CapacityGrams - used);
        }

        /// <summary>
        /// Waste the city sends to a partner's landfill under an agreement
        /// (issue #579) never fills its own: up to <paramref name="grams"/> of
        /// what its landfills took is taken off them again, the fullest first
        /// (ties by key). Returns the grams taken off.
        /// </summary>
        public long SendAway(long grams)
        {
            long left = Math.Max(0, grams);
            var keys = new List<long>();
            foreach (KeyValuePair<long, WasteFacilitySite> s in m_Sites)
            {
                if (s.Value.Kind == WasteFacilityKind.Landfill && Filled(s.Key) > 0) keys.Add(s.Key);
            }

            keys.Sort((a, b) => Filled(a) != Filled(b) ? Filled(b).CompareTo(Filled(a)) : a.CompareTo(b));
            long sent = 0;
            foreach (long key in keys)
            {
                if (left <= 0) break;
                long off = Math.Min(left, Filled(key));
                m_Filled[key] = Filled(key) - off;
                left -= off;
                sent += off;
            }

            Stats.Landfilled = Math.Max(0, Stats.Landfilled - sent);
            return sent;
        }

        /// <summary>Room left in all the working landfills, grams.</summary>
        public long LandfillRoom()
        {
            long g = 0;
            foreach (WasteFacilitySite s in m_Sites.Values)
            {
                if (s.Kind == WasteFacilityKind.Landfill) g += Room(s.Key);
            }

            return g;
        }

        /// <summary>
        /// A new day: today's intakes become yesterday's, and the fill of
        /// landfills no longer there is forgotten (ids are never reused).
        /// Call after <see cref="SetSites"/>.
        /// </summary>
        public void NewDay()
        {
            m_Yesterday.Clear();
            foreach (KeyValuePair<long, long> kv in m_Today) m_Yesterday[kv.Key] = kv.Value;
            m_Today.Clear();
            var gone = new List<long>();
            foreach (long key in m_Filled.Keys)
            {
                if (!m_Sites.ContainsKey(key)) gone.Add(key);
            }

            foreach (long key in gone) m_Filled.Remove(key);
        }

        /// <summary>The smell and noise of facilities at a place, 0 to 100: the worst one's, fading from full at it to none at its nuisance distance.</summary>
        public int NuisanceAt(float x, float z)
        {
            int worst = 0;
            foreach (WasteFacilitySite s in m_Sites.Values)
            {
                if (s.NuisanceMetres <= 0) continue;
                // A landfill smells while it holds waste, open or not; the others while they work.
                if (!(s.Working || s.Kind == WasteFacilityKind.Landfill && Filled(s.Key) > 0)) continue;
                double dx = s.X - x, dz = s.Z - z, d = Math.Sqrt(dx * dx + dz * dz);
                if (d >= s.NuisanceMetres) continue;
                int n = (int)((s.NuisanceMetres - d) * 100 / s.NuisanceMetres);
                if (n > worst) worst = n;
            }

            return Math.Min(100, worst);
        }

        // ---------------------------------------------------------------- the sink

        public WasteDisposal Accept(in WasteLoad load)
        {
            BeforeAccept?.Invoke();
            long grams = Math.Max(0, load.Grams);
            if (grams == 0 || m_Sites.Count == 0) return new WasteDisposal { Grams = 0 };

            (long recyclable, long organic, long residual) = WasteFacilityRules.Split(grams);
            long rejects;
            recyclable = Process(load, recyclable, WasteFacilityKind.Recycling, out rejects);
            residual += recyclable + rejects;
            organic = Process(load, organic, WasteFacilityKind.Composting, out rejects);
            residual += organic + rejects;
            residual = Dispose(load, residual, WasteFacilityKind.Incinerator);
            residual = Dispose(load, residual, WasteFacilityKind.Landfill);
            residual -= ExportInBulk(load, residual);
            return new WasteDisposal { Grams = grams - residual, CostCents = 0, Line = ExportWasteSink.Line };
        }

        /// <summary>Recycling or composting: takes what it has room for, recovers its share and sells it. Returns the grams not taken; <paramref name="rejects"/> what it took but could not recover.</summary>
        long Process(in WasteLoad load, long grams, WasteFacilityKind kind, out long rejects)
        {
            rejects = 0;
            while (grams > 0 && Cheapest(load, kind, out WasteFacilitySite site, out long station))
            {
                long took = Math.Min(grams, Room(site.Key));
                if (station != 0) took = Math.Min(took, Room(station));
                if (took <= 0) break;
                Take(load, site, station, took);
                long recovered = took * Math.Max(0, Math.Min(100, site.RecoveryPercent)) / 100;
                rejects += took - recovered;
                Stats.Rejects += took - recovered;
                if (kind == WasteFacilityKind.Recycling) Stats.Recycled += recovered;
                else Stats.Composted += recovered;
                long sale = WasteFacilityRules.PerTonne(recovered, site.PriceCentsPerTonne);
                if (sale > 0)
                {
                    Stats.RevenueCents += sale;
                    Receive?.Invoke("sales:" + WasteFacilitySpec.Name(kind), sale);
                }

                grams -= took;
            }

            return grams;
        }

        /// <summary>Incineration or landfill: takes what it has room for at its fee a tonne. Returns the grams not taken.</summary>
        long Dispose(in WasteLoad load, long grams, WasteFacilityKind kind)
        {
            while (grams > 0 && Cheapest(load, kind, out WasteFacilitySite site, out long station))
            {
                long took = Math.Min(grams, Room(site.Key));
                if (station != 0) took = Math.Min(took, Room(station));
                if (took <= 0) break;
                Take(load, site, station, took);
                if (kind == WasteFacilityKind.Landfill)
                {
                    m_Filled[site.Key] = Filled(site.Key) + took;
                    Stats.Landfilled += took;
                }
                else
                {
                    Stats.Incinerated += took;
                }

                Book("disposal:" + WasteFacilitySpec.Name(kind), WasteFacilityRules.PerTonne(took, site.FeeCentsPerTonne));
                grams -= took;
            }

            return grams;
        }

        /// <summary>Notes a facility's (and its station's) intake and books the haul there.</summary>
        void Take(in WasteLoad load, WasteFacilitySite site, long station, long grams)
        {
            if (site.Kind != WasteFacilityKind.Landfill) m_Today[site.Key] = Today(site.Key) + grams;
            long haul;
            if (station != 0)
            {
                WasteFacilitySite s = m_Sites[station];
                m_Today[station] = Today(station) + grams;
                Stats.Transferred += grams;
                haul = ViaCost(load, s, site, grams);
            }
            else
            {
                haul = WasteFacilityRules.Haul(grams, Distance(load.X, load.Z, site.X, site.Z), WasteFacilityRules.TruckCentsPerTonneKm);
            }

            Book(WasteFacilityRules.HaulLine, haul);
        }

        /// <summary>Through a transfer station: the trucks to it, its handling, the trailer on.</summary>
        static long ViaCost(in WasteLoad load, WasteFacilitySite station, WasteFacilitySite to, long grams) =>
            WasteFacilityRules.Haul(grams, Distance(load.X, load.Z, station.X, station.Z), WasteFacilityRules.TruckCentsPerTonneKm)
            + WasteFacilityRules.PerTonne(grams, WasteFacilityRules.TransferCentsPerTonne)
            + WasteFacilityRules.Haul(grams, Distance(station.X, station.Z, to.X, to.Z), WasteFacilityRules.BulkCentsPerTonneKm);

        /// <summary>
        /// The working facility of a kind with room that is cheapest to haul a
        /// tonne to from the load's depot (ties by key), and the transfer
        /// station with room to go through when that is cheaper (0: straight).
        /// </summary>
        bool Cheapest(in WasteLoad load, WasteFacilityKind kind, out WasteFacilitySite best, out long station)
        {
            best = default;
            station = 0;
            long bestCost = long.MaxValue;
            bool found = false;
            foreach (WasteFacilitySite s in m_Sites.Values)
            {
                if (s.Kind != kind || Room(s.Key) <= 0) continue;
                long direct = WasteFacilityRules.Haul(1_000_000, Distance(load.X, load.Z, s.X, s.Z), WasteFacilityRules.TruckCentsPerTonneKm);
                long cost = direct, via = 0;
                foreach (WasteFacilitySite t in m_Sites.Values)
                {
                    if (t.Kind != WasteFacilityKind.Transfer || Room(t.Key) <= 0) continue;
                    long c = ViaCost(load, t, s, 1_000_000);
                    if (c < cost)
                    {
                        cost = c;
                        via = t.Key;
                    }
                }

                if (cost < bestCost)
                {
                    bestCost = cost;
                    best = s;
                    station = via;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>
        /// What no facility took goes out of the map through the transfer
        /// station that makes it cheapest, while that is cheaper than the
        /// trucks taking it (<see cref="ExportCentsPerTonne"/>). Returns the grams sent.
        /// </summary>
        long ExportInBulk(in WasteLoad load, long grams)
        {
            long sent = 0;
            long saved = WasteFacilityRules.ExportHaulKm * (WasteFacilityRules.TruckCentsPerTonneKm - WasteFacilityRules.BulkCentsPerTonneKm);
            while (grams > 0)
            {
                long bestKey = 0, bestCost = 0;
                foreach (WasteFacilitySite t in m_Sites.Values)
                {
                    if (t.Kind != WasteFacilityKind.Transfer || Room(t.Key) <= 0) continue;
                    long c = WasteFacilityRules.Haul(1_000_000, Distance(load.X, load.Z, t.X, t.Z), WasteFacilityRules.TruckCentsPerTonneKm)
                        + WasteFacilityRules.TransferCentsPerTonne - saved;
                    if (c < bestCost)
                    {
                        bestCost = c;
                        bestKey = t.Key;
                    }
                }

                if (bestKey == 0) break;
                WasteFacilitySite s = m_Sites[bestKey];
                long took = Math.Min(grams, Room(bestKey));
                m_Today[bestKey] = Today(bestKey) + took;
                Stats.Transferred += took;
                Stats.ExportedInBulk += took;
                Book(WasteFacilityRules.HaulLine, WasteFacilityRules.Haul(took, Distance(load.X, load.Z, s.X, s.Z), WasteFacilityRules.TruckCentsPerTonneKm)
                    + WasteFacilityRules.PerTonne(took, WasteFacilityRules.TransferCentsPerTonne));
                Book(ExportWasteSink.Line, WasteFacilityRules.PerTonne(took, Math.Max(0, ExportCentsPerTonne - saved)));
                grams -= took;
                sent += took;
            }

            return sent;
        }

        void Book(string line, long cents)
        {
            if (cents <= 0) return;
            Stats.CostCents += cents;
            Pay?.Invoke(line, cents);
        }

        static double Distance(float ax, float az, float bx, float bz)
        {
            double dx = (double)ax - bx, dz = (double)az - bz;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        // ---------------------------------------------------------------- saved games

        /// <summary>Format of <see cref="Write"/>; 1 is the first.</summary>
        public const int SaveVersion = 1;

        /// <summary>Writes the totals, the landfills' fill and the intakes of today and yesterday, by key. Not the sites.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Stats.Recycled);
            w.Write(Stats.Composted);
            w.Write(Stats.Incinerated);
            w.Write(Stats.Landfilled);
            w.Write(Stats.Rejects);
            w.Write(Stats.Transferred);
            w.Write(Stats.ExportedInBulk);
            w.Write(Stats.CostCents);
            w.Write(Stats.RevenueCents);
            WriteGrams(w, m_Filled);
            WriteGrams(w, m_Today);
            WriteGrams(w, m_Yesterday);
        }

        /// <summary>Reads what <see cref="Write"/> wrote, replacing everything but the sites.</summary>
        public void Read(BinaryReader r, int version = SaveVersion)
        {
            Clear();
            Stats = new WasteFacilityStats
            {
                Recycled = r.ReadInt64(),
                Composted = r.ReadInt64(),
                Incinerated = r.ReadInt64(),
                Landfilled = r.ReadInt64(),
                Rejects = r.ReadInt64(),
                Transferred = r.ReadInt64(),
                ExportedInBulk = r.ReadInt64(),
                CostCents = r.ReadInt64(),
                RevenueCents = r.ReadInt64(),
            };
            ReadGrams(r, m_Filled);
            ReadGrams(r, m_Today);
            ReadGrams(r, m_Yesterday);
        }

        /// <summary>Empty landfills, no intakes, totals from the start. Keeps the sites.</summary>
        public void Clear()
        {
            m_Filled.Clear();
            m_Today.Clear();
            m_Yesterday.Clear();
            Stats = new WasteFacilityStats();
        }

        static void WriteGrams(BinaryWriter w, SortedDictionary<long, long> grams)
        {
            w.Write(grams.Count);
            foreach (KeyValuePair<long, long> kv in grams)
            {
                w.Write(kv.Key);
                w.Write(kv.Value);
            }
        }

        static void ReadGrams(BinaryReader r, SortedDictionary<long, long> grams)
        {
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                long key = r.ReadInt64();
                grams[key] = r.ReadInt64();
            }
        }
    }
}
