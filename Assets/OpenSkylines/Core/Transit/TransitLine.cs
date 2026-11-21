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

        /// <summary>The stops in the order a vehicle calls at them over a whole round (a loop's are its stops once; a two-way line's the outbound then the return).</summary>
        public List<long> RoundStops()
        {
            var list = new List<long>(Outbound);
            if (Shape == LineShape.TwoWay)
            {
                if (Return.Count > 0)
                {
                    list.AddRange(Return);
                }
                else
                {
                    for (int i = Outbound.Count - 1; i >= 0; i--)
                    {
                        list.Add(Outbound[i]);
                    }
                }
            }

            return list;
        }

        /// <summary>Where in <see cref="RoundStops"/> vehicles rest: the first stop, and for two-way lines the first stop of the return too.</summary>
        public List<int> TerminusIndices()
        {
            var list = new List<int> { 0 };
            if (Shape == LineShape.TwoWay && Outbound.Count > 0)
            {
                list.Add(Outbound.Count);
            }

            return list;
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
