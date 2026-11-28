using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Transit;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Freight trains (issue #207, docs/TRANSIT.md "Freight trains"): a freight
    /// service is a line of the service like any other (its trains hold blocks,
    /// wait at passing places and cross level crossings with the passenger
    /// trains), run with <see cref="RailFreight.Train"/>, between its yard
    /// (the first stop) and the railway end at the map edge. At each call the
    /// train unloads the goods for that stop, then loads those waiting there,
    /// standing for the time the wagons take (<see cref="RailFreight.HandlingSeconds"/>);
    /// goods handed in while it stood go with it when it leaves. The goods
    /// themselves are in <see cref="FreightBook"/>, which the economy's carrier
    /// owns and saves (TrafficFreightCarrier.Rail). At a freight yard (#208,
    /// <see cref="FreightYard"/>) the wagons are worked at the yard's rate and
    /// the train stands in its sidings when they have room, off the running line
    /// (<see cref="Run.InSiding"/>; not saved as such: a freight train standing
    /// at its yard holding no track is in the sidings, see ApplySaved).
    /// </summary>
    public sealed partial class BusService
    {
        /// <summary>The goods waiting for and aboard freight trains (the carrier's); null runs the freight trains empty.</summary>
        public RailFreightBook FreightBook { get; set; }

        readonly Dictionary<long, FreightYard> m_Yards = new Dictionary<long, FreightYard>();

        /// <summary>The freight yards (#208) by stop key, set before the lines are built (TransportSystem). A freight service whose yard is not one (a rail station) works as before.</summary>
        public void SetFreightYards(Dictionary<long, FreightYard> yards)
        {
            m_Yards.Clear();
            if (yards == null) return;
            foreach (KeyValuePair<long, FreightYard> kv in yards) m_Yards[kv.Key] = kv.Value;
        }

        /// <summary>The freight yard at a stop key, if it is one.</summary>
        public bool TryFreightYard(long key, out FreightYard yard) => m_Yards.TryGetValue(key, out yard);

        /// <summary>Freight trains standing in the sidings of the yard at <paramref name="key"/> now.</summary>
        public int TrainsInSidings(long key)
        {
            int n = 0;
            foreach (Line line in m_Lines)
            {
                if (!line.Freight || line.Round.Count == 0 || line.Round[0].Key != key) continue;
                foreach (Run run in line.Runs)
                {
                    if (run.InSiding) n++;
                }
            }

            return n;
        }

        /// <summary>Freight trains standing in sidings now, all yards (for the console).</summary>
        public int TrainsInSidings()
        {
            int n = 0;
            foreach (Line line in m_Lines)
            {
                if (!line.Freight) continue;
                foreach (Run run in line.Runs)
                {
                    if (run.InSiding) n++;
                }
            }

            return n;
        }

        /// <summary>Whether a freight train standing at its yard (the first place of its round) may be in the yard's sidings: a yard there with sidings for a whole train.</summary>
        bool YardHasSidings(Line line, int index) =>
            line.Freight && index == 0 && line.Round.Count > 0 && m_Yards.TryGetValue(line.Round[0].Key, out FreightYard yard) && yard.TrainsHeld > 0;

        /// <summary>
        /// A freight train that has pulled in at its yard runs into the sidings
        /// when they have room (#208): off the running line, it lets go of the
        /// track it held (its platform and the single track beyond), so passenger
        /// trains may pass and call while it is worked. It claims its way out
        /// again when it leaves, waiting at the signal like any train.
        /// </summary>
        void IntoSidings(Line line, Run run, int index)
        {
            if (!YardHasSidings(line, index) || run.InSiding) return;
            long key = line.Round[0].Key;
            if (TrainsInSidings(key) >= m_Yards[key].TrainsHeld) return;
            run.InSiding = true;
            foreach (long b in run.Onward) LetGo(b, run);
            run.Onward.Clear();
            Release(run);
        }

        /// <summary>Tells the book which freight services run now: their yard, their way out of the map and their trains. A suspended one carries nothing.</summary>
        void PublishFreightRoutes()
        {
            if (FreightBook == null)
            {
                return;
            }

            var routes = new List<FreightRoute>();
            foreach (Line line in m_Lines)
            {
                if (!line.Freight || line.Suspended || line.OutsideIndex <= 0 || line.Round.Count < 2)
                {
                    continue;
                }

                Point yard = line.Round[0];
                Point edge = line.Round[line.OutsideIndex];
                // At a freight yard (#208) the lorries go to its gates on the road side, as many at once as it has.
                bool isYard = m_Yards.TryGetValue(yard.Key, out FreightYard info);
                routes.Add(new FreightRoute
                {
                    Line = line.Number,
                    YardKey = yard.Key,
                    Yard = isYard ? info.Gate : new MapPoint((int)math.round(yard.Position.x), (int)math.round(yard.Position.y)),
                    EdgeKey = edge.Key,
                    Edge = new MapPoint((int)math.round(edge.Position.x), (int)math.round(edge.Position.y)),
                    Trains = line.Runs.Count,
                    LorryGates = isYard ? info.LorryGates : 0,
                });
            }

            FreightBook.SetRoutes(routes);
        }

        /// <summary>A freight train calls at a place of its round: goods for it off, goods waiting there on, and it stands while the wagons are handled.</summary>
        void ServeFreight(Line line, Run run, int index, ulong tick)
        {
            Stats.StopCalls++;
            int seconds = 0;
            RailFreightBook book = FreightBook;
            if (book != null && index >= 0 && index < line.Round.Count)
            {
                int train = line.Runs.IndexOf(run);
                long key = line.Round[index].Key;
                // A freight yard works the wagons at its own rate (#208); a station standing in for one, at the reach stackers'.
                int perWagon = m_Yards.TryGetValue(key, out FreightYard yard) ? yard.SecondsPerWagon : RailFreight.SecondsPerWagon;
                int off = RailFreight.HandlingSeconds(book.KgToUnload(line.Number, train, key), perWagon);
                ulong unloaded = tick + (ulong)off * (ulong)SimConstants.TicksPerSecond;
                book.Unload(line.Number, train, key, unloaded);
                seconds = off + RailFreight.HandlingSeconds(book.Load(line.Number, train, key, unloaded, RailFreight.TrainKg), perWagon);
            }

            run.ArrivedTick = tick;
            run.DwellSeconds = seconds;
            run.ReadyTick = tick + (ulong)seconds * (ulong)SimConstants.TicksPerSecond;
            IntoSidings(line, run, index);
        }

        /// <summary>A freight train leaving a terminus takes the goods handed in there since it was loaded, as far as it has room.</summary>
        void LoadLateFreight(Line line, Run run, ulong tick)
        {
            if (FreightBook == null || run.At < 0 || run.At >= line.Round.Count)
            {
                return;
            }

            FreightBook.Load(line.Number, line.Runs.IndexOf(run), line.Round[run.At].Key, tick, RailFreight.TrainKg);
        }

        /// <summary>Kilograms of goods aboard a freight train (for the vehicle panel).</summary>
        public long FreightAboardKg(Line line, Run run) =>
            FreightBook == null || line == null || !line.Freight ? 0 : FreightBook.AboardKg(line.Number, line.Runs.IndexOf(run));
    }
}
