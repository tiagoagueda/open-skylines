using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>How a line turns round at its ends.</summary>
    public enum LineShape : byte
    {
        /// <summary>
        /// A circle: from the last stop straight on to the first. The first stop
        /// is the terminus where vehicles rest and drivers change.
        /// </summary>
        Loop,

        /// <summary>
        /// There and back: out through the stops to the far terminus, rest,
        /// then back through the return stops (the outbound ones reversed
        /// unless the line names its own, for the stop across the street)
        /// and rest again at the first terminus.
        /// </summary>
        TwoWay,
    }

    /// <summary>
    /// A public transport line of any mode: its stops in each direction, its
    /// shape, the vehicles that run it, who operates it and its timetable.
    /// Plain data, the same for buses, trams, metros, trains and ferries.
    /// </summary>
    public sealed class TransitLine
    {
        public int Id;

        /// <summary>What passengers see: "1", "702", "E28", "M2".</summary>
        public string Label;

        public TransitMode Mode;
        public LineShape Shape = LineShape.TwoWay;

        /// <summary>Line colour on maps and vehicles, 0xRRGGBB.</summary>
        public int Colour = 0xE0A000;

        /// <summary><see cref="TransitVehicleType.Id"/> of the vehicles it runs.</summary>
        public string VehicleType;

        /// <summary><see cref="TransitOperator.Id"/> running it.</summary>
        public string Operator = TransitOperator.MunicipalId;

        /// <summary>The depot (or yard, or berth) its vehicles start from and return to.</summary>
        public long Depot;

        /// <summary>Outbound stops, and for two-way lines the return stops (empty: the outbound ones reversed).</summary>
        public readonly List<long> Outbound = new List<long>();
        public readonly List<long> Return = new List<long>();

        public Timetable Timetable = Timetable.UrbanDefault();

        /// <summary>Most vehicles the player lets it run; 0 lets the plan decide.</summary>
        public int MaxVehicles;

        /// <summary>
        /// The stops in the order a vehicle calls at them over a whole round.
        /// A loop's are its stops once. A two-way line's are the outbound
        /// stops then the return ones; where the return starts at the far
        /// terminus's own stop (always, when the return is the outbound
        /// reversed) that stop is called at once, and the same at the first
        /// terminus: 1 2 3 4 3 2, then round again.
        /// </summary>
        public List<long> RoundStops()
        {
            var list = new List<long>(Outbound);
            if (Shape != LineShape.TwoWay || Outbound.Count == 0)
            {
                return list;
            }

            foreach (long key in ReturnStops())
            {
                if (list[list.Count - 1] != key)
                {
                    list.Add(key);
                }
            }

            if (list.Count > 1 && list[list.Count - 1] == list[0])
            {
                list.RemoveAt(list.Count - 1);
            }

            return list;
        }

        List<long> ReturnStops()
        {
            if (Return.Count > 0)
            {
                return Return;
            }

            var back = new List<long>(Outbound);
            back.Reverse();
            return back;
        }

        /// <summary>Where in <see cref="RoundStops"/> vehicles rest: the first stop, and for two-way lines where the return starts.</summary>
        public List<int> TerminusIndices()
        {
            var list = new List<int> { 0 };
            if (Shape == LineShape.TwoWay && Outbound.Count > 0)
            {
                List<long> back = ReturnStops();
                bool shared = back.Count > 0 && back[0] == Outbound[Outbound.Count - 1];
                list.Add(shared ? Outbound.Count - 1 : Outbound.Count);
            }

            return list;
        }

        /// <summary>
        /// For each place of the round, the furthest place a rider who boards
        /// there may stay on to, counting on past the end of the round (so it
        /// may be more than the round's length): on a loop, all the way round
        /// but one stop; on a two-way line, to the end of the direction they
        /// boarded (riders get off at the far terminus).
        /// </summary>
        public int[] SegmentEnds()
        {
            List<long> round = RoundStops();
            int n = round.Count;
            var ends = new int[n];
            if (Shape == LineShape.Loop || n < 2)
            {
                for (int i = 0; i < n; i++)
                {
                    ends[i] = i + n - 1;
                }

                return ends;
            }

            List<int> termini = TerminusIndices();
            int far = termini[1];
            bool farShared = far == Outbound.Count - 1;
            bool firstShared = RoundWrapsShared();
            for (int i = 0; i < n; i++)
            {
                if (i < far)
                {
                    ends[i] = farShared ? far : far - 1;
                }
                else
                {
                    ends[i] = firstShared ? n : n - 1;
                }
            }

            return ends;
        }

        // Whether the return ends at the first stop itself (it was dropped from the round's end as a repeat).
        bool RoundWrapsShared()
        {
            List<long> back = ReturnStops();
            return back.Count > 0 && back[back.Count - 1] == Outbound[0];
        }

        /// <summary>Whether the line is usable: at least two stops, and a two-way line's return as long as it needs.</summary>
        public bool IsValid => Outbound.Count >= 2 && (Shape == LineShape.Loop || Return.Count == 0 || Return.Count >= 2);
    }

    /// <summary>
    /// What it takes to run a line to its timetable: the round in seconds,
    /// the rest at each terminus and the vehicles the headway needs. A line
    /// short of vehicles runs them as evenly as it can, at a longer headway.
    /// </summary>
    public readonly struct ServicePlan
    {
        /// <summary>Seconds of running and stopping over one round, without rests.</summary>
        public readonly float RunningSeconds;

        /// <summary>Seconds a vehicle rests at each terminus, and over the whole round.</summary>
        public readonly int LayoverSeconds;
        public readonly int Termini;

        public readonly TransitMode Mode;

        public ServicePlan(TransitMode mode, float runningSeconds, int termini)
        {
            Mode = mode;
            RunningSeconds = Math.Max(0f, runningSeconds);
            Termini = Math.Max(1, termini);
            int share = (int)(RunningSeconds * TransitModes.LayoverShareBp(mode) / 10_000f / Termini);
            LayoverSeconds = Math.Max(TransitModes.MinLayoverSeconds(mode), share);
        }

        /// <summary>One whole round including the rests: the time between a vehicle's departures from the first stop.</summary>
        public float CycleSeconds => RunningSeconds + LayoverSeconds * Termini;

        /// <summary>Vehicles needed to leave the first stop every <paramref name="headwaySeconds"/>.</summary>
        public int VehiclesFor(int headwaySeconds) => headwaySeconds <= 0 ? 0 : (int)Math.Ceiling(CycleSeconds / headwaySeconds - 1e-4);

        /// <summary>Headway the line actually runs with <paramref name="vehicles"/> when it wants <paramref name="headwaySeconds"/>: never shorter than the cycle allows.</summary>
        public int HeadwayWith(int vehicles, int headwaySeconds)
        {
            if (headwaySeconds <= 0 || vehicles <= 0)
            {
                return 0;
            }

            return Math.Max(headwaySeconds, (int)Math.Ceiling(CycleSeconds / vehicles));
        }

        /// <summary>Spare vehicles a fleet keeps for breakdowns and maintenance: one in ten, at least one.</summary>
        public static int Spares(int vehicles) => vehicles <= 0 ? 0 : Math.Max(1, (vehicles + 9) / 10);

        /// <summary>The plan of a line from its legs' running seconds and a dwell per stop.</summary>
        public static ServicePlan Of(TransitLine line, IReadOnlyList<float> legSeconds, float dwellSecondsPerStop)
        {
            float total = 0f;
            foreach (float s in legSeconds)
            {
                total += s;
            }

            int stops = line.RoundStops().Count;
            return new ServicePlan(line.Mode, total + stops * dwellSecondsPerStop, line.TerminusIndices().Count);
        }
    }
}
