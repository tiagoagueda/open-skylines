using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// The numbers of waste generation and collection (issue #283,
    /// docs/design/SERVICES.md "Garbage"). Constants for now; a ruleset may
    /// make them settings later.
    /// </summary>
    public static class WasteRules
    {
        /// <summary>The service category whose vehicles collect waste (named after the rulesets' <c>services</c> entry).</summary>
        public const string Category = "garbage";

        /// <summary>The handler key of collection calls.</summary>
        public const string CallKind = "waste.collect";

        /// <summary>Household waste per resident a day, grams (about 480 kg a year, the EU mean).</summary>
        public const int ResidentGramsPerDay = 1_300;

        /// <summary>Waste of shops, offices, workshops and farms per worker a day, grams.</summary>
        public const int WorkerGramsPerDay = 600;

        /// <summary>A building calls for collection once this much has piled up, grams...</summary>
        public const long CallGrams = 100_000;

        /// <summary>...or once it has had waste this many days since its last collection.</summary>
        public const int CallAfterDays = 3;

        /// <summary>Waiting calls give up after this long on the movement clock (an hour; the building calls again the next day).</summary>
        public const ulong CallExpiresTicks = 3600UL * SimConstants.TicksPerSecond;

        /// <summary>Waste of up to this many days of the building's own output does no harm; it is in the bins.</summary>
        public const int NuisanceFromDays = 3;

        /// <summary>At this many days' worth piled up the nuisance is full (100).</summary>
        public const int NuisanceFullDays = 14;

        /// <summary>Quality of life points (and so satisfaction) lost at full nuisance.</summary>
        public const int QualityLoss = 20;

        /// <summary>Healthcare points (health over the years) lost at full nuisance: rats, flies, smell.</summary>
        public const int HealthLoss = 15;

        /// <summary>Share of a plot's value lost at full nuisance, thousandths.</summary>
        public const int LandValueLossPermille = 300;

        /// <summary>What a building with these people makes a day, grams.</summary>
        public static int DailyGrams(int residents, int workers) =>
            (int)Math.Min(int.MaxValue, (long)Math.Max(0, residents) * ResidentGramsPerDay + (long)Math.Max(0, workers) * WorkerGramsPerDay);

        /// <summary>
        /// How bad a pile is, 0 to 100: nothing up to <see cref="NuisanceFromDays"/>
        /// of the building's own output, full at <see cref="NuisanceFullDays"/>.
        /// A building that makes nothing (emptied) but still has a pile counts it against a resident's output.
        /// </summary>
        public static int Nuisance(long grams, int dailyGrams)
        {
            if (grams <= 0) return 0;
            long daily = Math.Max(dailyGrams, ResidentGramsPerDay);
            long over = grams * 100 / daily - NuisanceFromDays * 100L; // hundredths of a day
            if (over <= 0) return 0;
            long n = over / (NuisanceFullDays - NuisanceFromDays);
            return (int)Math.Min(100, n);
        }

        /// <summary>Quality of life points lost to a nuisance of 0 to 100.</summary>
        public static int QualityPenalty(int nuisance) => Math.Max(0, Math.Min(100, nuisance)) * QualityLoss / 100;

        /// <summary>Healthcare points lost to a nuisance of 0 to 100.</summary>
        public static int HealthPenalty(int nuisance) => Math.Max(0, Math.Min(100, nuisance)) * HealthLoss / 100;

        /// <summary>A plot's value under a nuisance of 0 to 100, thousandths of what it would be (1000: none).</summary>
        public static int LandValuePermille(int nuisance) => 1000 - Math.Max(0, Math.Min(100, nuisance)) * LandValueLossPermille / 100;
    }

    /// <summary>One building that makes waste today: its plot (a stable key), where it is, and who is in it.</summary>
    public struct WasteSource
    {
        public ulong Plot;
        public float X;
        public float Z;
        public int Residents;
        public int Workers;
    }

    /// <summary>The waste at one building (<see cref="WasteLedger"/>).</summary>
    public sealed class WasteSite
    {
        public ulong Plot { get; internal set; }
        public float X { get; internal set; }
        public float Z { get; internal set; }

        /// <summary>Waste waiting there, grams.</summary>
        public long Grams { get; internal set; }

        /// <summary>What it makes a day now, grams.</summary>
        public int DailyGrams { get; internal set; }

        /// <summary>Days since its waste was last collected (or since it had none).</summary>
        public int Days { get; internal set; }

        /// <summary>The collection call made for it (<see cref="ServiceDispatcher"/> job id), or 0.</summary>
        public long Job { get; internal set; }

        /// <summary>How bad its pile is, 0 to 100 (<see cref="WasteRules.Nuisance"/>).</summary>
        public int Nuisance => WasteRules.Nuisance(Grams, DailyGrams);
    }

    /// <summary>A truckload of waste brought back to a depot, for a <see cref="IWasteSink"/> to take.</summary>
    public struct WasteLoad
    {
        /// <summary>The service building the truck came back to (<see cref="ServicePoint.Id"/>), and where it is.</summary>
        public int Depot;
        public float X;
        public float Z;

        /// <summary>Grams of waste.</summary>
        public long Grams;

        /// <summary>Movement-clock tick it arrived.</summary>
        public ulong Tick;
    }

    /// <summary>What a sink did with (part of) a load.</summary>
    public struct WasteDisposal
    {
        /// <summary>Grams it took; the rest goes on to the next sink.</summary>
        public long Grams;

        /// <summary>What it costs the city, cents (0 for a sink whose costs are its buildings' upkeep).</summary>
        public long CostCents;

        /// <summary>The budget line the cost is booked on (<c>disposal:...</c>).</summary>
        public string Line;
    }

    /// <summary>
    /// Where collected waste goes (issue #283; landfills, recycling,
    /// incineration and transfer stations implement it in issue #284). Sinks
    /// are tried in order (<see cref="WasteLedger.Sinks"/>); whatever none of
    /// them takes is trucked out of the map (<see cref="ExportWasteSink"/>).
    /// A sink is code, not state: register it when the world is made; a sink
    /// with state (a landfill filling up) saves that itself. It must be
    /// deterministic (called in a fixed order, on the movement clock).
    /// </summary>
    public interface IWasteSink
    {
        /// <summary>Takes as much of <paramref name="load"/> as it can (0 to all of it).</summary>
        WasteDisposal Accept(in WasteLoad load);
    }

    /// <summary>
    /// The default sink: the waste is trucked out of the map to the region's
    /// facilities, at a gate fee and haul per tonne booked on the budget line
    /// <c>disposal:export</c>. Takes everything.
    /// </summary>
    public sealed class ExportWasteSink : IWasteSink
    {
        /// <summary>Budget line of the cost.</summary>
        public const string Line = "disposal:export";

        /// <summary>Cents a tonne (€ 140: a landfill gate fee and tax, and the haul out).</summary>
        public long CentsPerTonne = 14_000;

        public WasteDisposal Accept(in WasteLoad load) => new WasteDisposal
        {
            Grams = Math.Max(0, load.Grams),
            CostCents = (Math.Max(0, load.Grams) * CentsPerTonne + 500_000) / 1_000_000,
            Line = Line,
        };
    }

    /// <summary>What waste has done since the game started (saved).</summary>
    public sealed class WasteStats
    {
        public long GeneratedGrams;
        public long CollectedGrams;
        public long DeliveredGrams;
        public long DisposalCents;

        /// <summary>Waste lost on a truck whose depot was pulled down, or on demolished buildings, grams.</summary>
        public long LostGrams;
    }

    /// <summary>
    /// Waste at the city's buildings (issue #283): each day every building
    /// makes waste for its residents and workers (<see cref="Day"/>), which
    /// piles up until a refuse truck takes it (<see cref="Collect"/>); trucks
    /// bring it back to their depot, and it goes to the sinks (<see cref="Deliver"/>).
    /// A pile older than a few days' output is a nuisance at the building
    /// (<see cref="NuisanceAt"/>): quality of life, health and land value.
    /// Pure and deterministic (sites by plot key, integer grams) and saved
    /// (<see cref="Write"/>).
    /// </summary>
    public sealed class WasteLedger
    {
        readonly SortedDictionary<ulong, WasteSite> m_Sites = new SortedDictionary<ulong, WasteSite>();
        readonly Dictionary<long, ulong> m_ByPlace = new Dictionary<long, ulong>();
        readonly ExportWasteSink m_Export = new ExportWasteSink();

        /// <summary>Where collected waste goes, tried in order before it is trucked out (<see cref="ExportWasteSink"/>). Not saved.</summary>
        public List<IWasteSink> Sinks { get; } = new List<IWasteSink>();

        /// <summary>The last resort: out of the map, at a cost.</summary>
        public ExportWasteSink Export => m_Export;

        public WasteStats Stats { get; private set; } = new WasteStats();

        /// <summary>Every building with waste or making it, by plot key.</summary>
        public IEnumerable<WasteSite> Sites => m_Sites.Values;

        public int Count => m_Sites.Count;

        /// <summary>Changes whenever a pile changes, for caches (land value, maps). Not saved.</summary>
        public int Version { get; private set; }

        public WasteSite Site(ulong plot) => m_Sites.TryGetValue(plot, out WasteSite s) ? s : null;

        /// <summary>Waste waiting at all buildings, grams.</summary>
        public long WaitingGrams
        {
            get
            {
                long g = 0;
                foreach (WasteSite s in m_Sites.Values) g += s.Grams;
                return g;
            }
        }

        /// <summary>The site at a place (a home's position, a footprint's centre, to the decimetre), or null.</summary>
        public WasteSite At(float x, float z) =>
            m_ByPlace.TryGetValue(ServiceSite.KeyOf(x, z), out ulong plot) ? Site(plot) : null;

        /// <summary>The nuisance of the pile at a place, 0 to 100; 0 where there is no building with waste.</summary>
        public int NuisanceAt(float x, float z) => At(x, z)?.Nuisance ?? 0;

        /// <summary>
        /// One day: every building in <paramref name="sources"/> makes its day's
        /// waste (sources on the same plot together); buildings no longer there
        /// are dropped with their waste. Returns the collection calls of dropped
        /// buildings, to cancel, in plot order.
        /// </summary>
        public List<long> Day(IEnumerable<WasteSource> sources)
        {
            var today = new SortedDictionary<ulong, WasteSource>();
            if (sources != null)
            {
                foreach (WasteSource s in sources)
                {
                    if (today.TryGetValue(s.Plot, out WasteSource same))
                    {
                        same.Residents += s.Residents;
                        same.Workers += s.Workers;
                        today[s.Plot] = same;
                    }
                    else
                    {
                        today[s.Plot] = s;
                    }
                }
            }

            var cancel = new List<long>();
            var gone = new List<ulong>();
            foreach (KeyValuePair<ulong, WasteSite> kv in m_Sites)
            {
                if (!today.ContainsKey(kv.Key)) gone.Add(kv.Key);
            }

            foreach (ulong plot in gone)
            {
                WasteSite s = m_Sites[plot];
                if (s.Job != 0) cancel.Add(s.Job);
                Stats.LostGrams += s.Grams;
                m_Sites.Remove(plot);
            }

            foreach (WasteSource src in today.Values)
            {
                int daily = WasteRules.DailyGrams(src.Residents, src.Workers);
                if (!m_Sites.TryGetValue(src.Plot, out WasteSite site))
                {
                    if (daily <= 0) continue;
                    site = new WasteSite { Plot = src.Plot };
                    m_Sites[src.Plot] = site;
                }

                site.X = src.X;
                site.Z = src.Z;
                site.DailyGrams = daily;
                site.Grams += daily;
                Stats.GeneratedGrams += daily;
                if (site.Grams > 0) site.Days++;
                else site.Days = 0;
            }

            // An empty building with nothing left to collect is dropped.
            var empty = new List<ulong>();
            foreach (WasteSite s in m_Sites.Values)
            {
                if (s.DailyGrams <= 0 && s.Grams <= 0 && s.Job == 0) empty.Add(s.Plot);
            }

            foreach (ulong plot in empty) m_Sites.Remove(plot);
            Reindex();
            return cancel;
        }

        /// <summary>Buildings that should call a truck now: no call out, and enough waste or old enough. In plot order.</summary>
        public List<WasteSite> Due()
        {
            var due = new List<WasteSite>();
            foreach (WasteSite s in m_Sites.Values)
            {
                if (s.Job == 0 && s.Grams > 0 && (s.Grams >= WasteRules.CallGrams || s.Days >= WasteRules.CallAfterDays)) due.Add(s);
            }

            return due;
        }

        /// <summary>Notes the call made for a building.</summary>
        public void SetJob(ulong plot, long job)
        {
            if (m_Sites.TryGetValue(plot, out WasteSite s)) s.Job = job;
        }

        /// <summary>The call for a building ended (failed or done): it may call again.</summary>
        public void Release(ulong plot, long job)
        {
            if (m_Sites.TryGetValue(plot, out WasteSite s) && s.Job == job) s.Job = 0;
        }

        /// <summary>A truck takes up to <paramref name="roomGrams"/> of a building's waste; returns grams taken.</summary>
        public long Collect(ulong plot, long roomGrams)
        {
            if (!m_Sites.TryGetValue(plot, out WasteSite s) || roomGrams <= 0) return 0;
            long taken = Math.Min(s.Grams, roomGrams);
            s.Grams -= taken;
            if (s.Grams == 0) s.Days = 0;
            Stats.CollectedGrams += taken;
            Version++;
            return taken;
        }

        /// <summary>
        /// A truckload back at its depot goes to the sinks in order, the rest out of
        /// the map; <paramref name="pay"/> books each cost (line, cents). Returns the total cost.
        /// </summary>
        public long Deliver(in WasteLoad load, Action<string, long> pay)
        {
            long left = Math.Max(0, load.Grams);
            long cost = 0;
            foreach (IWasteSink sink in Sinks)
            {
                if (left <= 0) break;
                WasteLoad part = load;
                part.Grams = left;
                WasteDisposal d = sink.Accept(part);
                long took = Math.Max(0, Math.Min(left, d.Grams));
                left -= took;
                cost += Book(d.Line, d.CostCents, pay);
            }

            if (left > 0)
            {
                WasteLoad rest = load;
                rest.Grams = left;
                WasteDisposal d = m_Export.Accept(rest);
                cost += Book(d.Line, d.CostCents, pay);
            }

            Stats.DeliveredGrams += Math.Max(0, load.Grams);
            Stats.DisposalCents += cost;
            return cost;
        }

        static long Book(string line, long cents, Action<string, long> pay)
        {
            if (cents <= 0) return 0;
            pay?.Invoke(string.IsNullOrEmpty(line) ? ExportWasteSink.Line : line, cents);
            return cents;
        }

        /// <summary>Waste on a truck that will never get back (its depot was pulled down).</summary>
        public void Lose(long grams) => Stats.LostGrams += Math.Max(0, grams);

        void Reindex()
        {
            m_ByPlace.Clear();
            foreach (WasteSite s in m_Sites.Values) m_ByPlace[ServiceSite.KeyOf(s.X, s.Z)] = s.Plot;
            Version++;
        }

        // ---------------------------------------------------------------- saved games

        /// <summary>Format of <see cref="Write"/>; 1 is the first.</summary>
        public const int SaveVersion = 1;

        /// <summary>Writes the totals and every site, by plot. Not the sinks.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Stats.GeneratedGrams);
            w.Write(Stats.CollectedGrams);
            w.Write(Stats.DeliveredGrams);
            w.Write(Stats.DisposalCents);
            w.Write(Stats.LostGrams);
            w.Write(m_Sites.Count);
            foreach (WasteSite s in m_Sites.Values)
            {
                w.Write(s.Plot);
                w.Write(s.X);
                w.Write(s.Z);
                w.Write(s.Grams);
                w.Write(s.DailyGrams);
                w.Write(s.Days);
                w.Write(s.Job);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote, replacing everything but the sinks.</summary>
        public void Read(BinaryReader r, int version = SaveVersion)
        {
            m_Sites.Clear();
            Stats = new WasteStats
            {
                GeneratedGrams = r.ReadInt64(),
                CollectedGrams = r.ReadInt64(),
                DeliveredGrams = r.ReadInt64(),
                DisposalCents = r.ReadInt64(),
                LostGrams = r.ReadInt64(),
            };
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var s = new WasteSite
                {
                    Plot = r.ReadUInt64(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    Grams = r.ReadInt64(),
                    DailyGrams = r.ReadInt32(),
                    Days = r.ReadInt32(),
                    Job = r.ReadInt64(),
                };
                m_Sites[s.Plot] = s;
            }

            Reindex();
        }

        /// <summary>No waste anywhere, totals from the start. Keeps the sinks.</summary>
        public void Clear()
        {
            m_Sites.Clear();
            Stats = new WasteStats();
            Reindex();
        }
    }

    /// <summary>
    /// What refuse trucks do at their calls (registered for <see cref="WasteRules.CallKind"/>):
    /// on arrival they take what is there, up to the room left (call amounts and
    /// truck capacity are kilograms); back at the depot, each stop's load goes
    /// to the sinks. A failed call lets the building call again.
    /// </summary>
    public sealed class WasteCollectionHandler : ServiceJobHandler
    {
        readonly WasteLedger m_Ledger;
        readonly Action<string, long> m_Pay;

        /// <param name="pay">Books disposal costs on the budget (line, cents); null: free.</param>
        public WasteCollectionHandler(WasteLedger ledger, Action<string, long> pay)
        {
            m_Ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
            m_Pay = pay;
        }

        public override void Arrived(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
        {
            ulong plot = (ulong)job.Call.Target;
            int roomKg = dispatcher.RoomLeft(job);
            long taken = m_Ledger.Collect(plot, roomKg == int.MaxValue ? long.MaxValue : roomKg * 1000L);
            // Loads are whole kilograms: what is short of a kilogram is rounded up.
            dispatcher.SetLoaded(job, (int)Math.Min(int.MaxValue, (taken + 999) / 1000));
            m_Ledger.Release(plot, job.Id);
        }

        public override void Returned(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
        {
            if (job.Loaded <= 0) return;
            ServicePoint depot = default;
            foreach (ServicePoint p in dispatcher.Buildings)
            {
                if (p.Id == job.Building)
                {
                    depot = p;
                    break;
                }
            }

            m_Ledger.Deliver(new WasteLoad { Depot = job.Building, X = depot.X, Z = depot.Z, Grams = job.Loaded * 1000L, Tick = tick }, m_Pay);
        }

        public override void Failed(ServiceDispatcher dispatcher, ServiceJob job, ServiceJobEnd why, ulong tick) =>
            m_Ledger.Release((ulong)job.Call.Target, job.Id);
    }
}
